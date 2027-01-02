using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class GameLearningTests
{
    [Fact]
    public void BenchmarkAndOrdinaryLaunchShareTheNormalizedReservation()
    {
        string target=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"UT2004.exe");
        string alternate=Path.Combine(Path.GetDirectoryName(target)!,"temp","..","ut2004.exe");
        using(var ordinary=GameStart.Reserve(GameStart.Target(target)))
        {
            Assert.NotNull(ordinary);
            Assert.Null(CinemaAndSystemService.ReserveBenchmark(alternate));
        }
        using var benchmark=CinemaAndSystemService.ReserveBenchmark(alternate);
        Assert.NotNull(benchmark);
        Assert.Null(GameStart.Reserve(GameStart.Target(target)));
        Assert.Null(CinemaAndSystemService.ReserveBenchmark("UT2004.exe"));
    }

    [Theory]
    [InlineData(true,false,false,true,false)]
    [InlineData(true,false,true,false,false)]
    [InlineData(true,false,true,true,true)]
    [InlineData(true,true,false,false,true)]
    [InlineData(false,true,false,true,false)]
    [InlineData(false,true,true,true,true)]
    public void BenchmarkChecksTheSelectedHookAndRequiresAUsableFallbackWhenDisabled(
        bool connected,bool hook,bool fallback,bool presentMon,bool expected)
    {
        string file=Path.Combine("System","UT2004.exe");
        bool ready=GameMetricsOverlayService.BenchmarkRecorderAvailable(file,connected,fallback,
            name=>{Assert.Equal("UT2004.exe",name);return hook;},
            ()=>{Assert.True(fallback);return presentMon;},(path,name)=>path==file && name=="UT2004.exe");
        Assert.Equal(expected,ready);
    }

    [Theory]
    [InlineData("PresentMon.exe",true)]
    [InlineData("presentmon-2.6.0-X64.EXE",true)]
    [InlineData("PresentMon-2.6.0-x64-Setup.exe",false)]
    [InlineData("PresentMonService.exe",false)]
    [InlineData("PresentMonUI.exe",false)]
    [InlineData("AMD PresentMon-x64.exe",false)]
    [InlineData("PresentMon.exe.old",false)]
    public void RecorderDiscoveryAcceptsOnlyCliFilenames(string name,bool expected) =>
        Assert.Equal(expected,GameMetricsOverlayService.IsPresentMonCli(Path.Combine("tools","PresentMon",name)));

    [Theory]
    [InlineData("Stutter storm (12 spikes) — check background apps / cap")]
    [InlineData("Cooling")]
    public void CompactShortSlotPreservesWarningsAndFrameValuesAcrossLongTitles(string warning)
    {
        var s=new OverlayLiveSnapshot
        {
            IsGameActive=true,ActiveApp=new string('x',120),ActiveApi="DX12/DXGI",
            LiveFps=120,Low1Fps=100,FrameMs=10,CaptureState="PresentMon",
            ActiveAlert=warning=="Cooling"?warning+new string('!',113):warning
        };
        var text=OverlayHud.Mirror(s,new(){Mode="Compact"});
        Assert.True(text.Length>255);
        string slot=OverlayHud.ShortMirror(text);
        Assert.True(slot.Length<=255);
        Assert.Contains(s.ActiveAlert.Replace('—','-'),slot);
        Assert.Contains("DX12/DXGI",slot);
        Assert.Contains("120 FPS   1% 100   10.0 ms   PresentMon",slot);
        Assert.All(slot.Split('\n'),line=>
        {
            Assert.StartsWith("<C=",line);
            Assert.EndsWith("<C>",line);
        });
    }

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
        EvidenceVersion=1,GpuProfile="Stock",StutterFloorMs=22,StutterMultiplier=2.2,
        Stutters=1, StuttersPerMin=1, StutterThresholdMs=22, StutterEvents=[new(7,38)]
    };

    private static JsonElement View(params GamePerfSession[] rows) =>
        JsonSerializer.SerializeToElement(GameLearning.Build(rows,"installation","machine","screen",98),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
    private static string Status(params GamePerfSession[] rows) => View(rows).GetProperty("status").GetString()!;

    [Fact]
    public void AutomaticBenchmarksNeedAForegroundMatchForPresentMonAndMustRespectHooks()
    {
        const string file=@"D:\UT2004\System\UT2004.exe";
        Assert.False(GameMetricsOverlayService.BenchmarkRecorderAvailable(file,false,true,_=>null,()=>true,(_,_)=>false));
        Assert.True(GameMetricsOverlayService.BenchmarkRecorderAvailable(file,true,true,_=>true,()=>false,(_,_)=>false));
        Assert.True(GamesCoopAndOverlaysService.HasBenchmarkHooks(new(){PreLaunchScript="prepare"},""));
        Assert.True(GamesCoopAndOverlaysService.HasBenchmarkHooks(null,"prepare"));
        Assert.False(GamesCoopAndOverlaysService.HasBenchmarkHooks(new()," "));
    }

    [Fact]
    public void TuningRequiresTwoRepeatsAndMatchingGameplayWithoutThermalWarnings()
    {
        var runs = new[] { Run("B",true),Run("A"),Run("B",true),Run("A") };
        foreach (var run in runs)
        {
            run.RecordedGoal="balanced";
            run.GameplayPolicyKey="unchanged";
            run.ObservedCap=120;
            run.DriverTuningKey=run.ReviewLabel;
            run.DriverTuning="Tuning "+run.ReviewLabel;
            run.PeakGpuTemp=69;
            run.PeakGpuHotSpot=82;
        }
        Assert.Equal("comparison",Status(runs[..2]));
        Assert.Equal("suggestion",Status(runs));
        Assert.Equal("B",View(runs).GetProperty("preferredTuning").GetProperty("label").GetString());
        runs[3].ObservedCap=null;
        Assert.Equal("incompatible",Status(runs));
        runs[3].ObservedCap=60;
        Assert.Equal("incompatible",Status(runs));
        runs[3].ObservedCap=120;
        runs[0].GameplayPolicyKey="different";
        Assert.Equal("incompatible",Status(runs));
        runs[0].GameplayPolicyKey="unchanged";
        var hot=Run("ignore");
        hot.DriverTuningKey="B";
        hot.PeakGpuTemp=104;
        Assert.Equal("blocked",Status([..runs,hot]));
        hot.PeakGpuTemp=70;
        hot.WheaDelta=1;
        Assert.Equal("blocked",Status([..runs,hot]));
        hot.HardwareKey="";
        Assert.Equal("blocked",Status([..runs,hot]));
        hot.HardwareKey="Mixed";
        Assert.Equal("blocked",Status([..runs,hot]));
        hot.HardwareKey="previous-machine";
        Assert.Equal("suggestion",Status([..runs,hot]));
        runs[0].DriverTuningKey="unavailable";
        Assert.Equal("incompatible",Status(runs));
    }

    [Fact]
    public void RecordedFrameLimitIsPartOfTheGamePolicy()
    {
        var a=new GamePerfSession{ObservedCap=60};
        var b=new GamePerfSession{ObservedCap=120};
        Assert.True(GameMetricsOverlayService.StampCaptureEvidence(a,"policy","Stock",22,2.2));
        Assert.True(GameMetricsOverlayService.StampCaptureEvidence(b,"policy","Stock",22,2.2));
        Assert.NotEqual(a.GameplayPolicyKey,b.GameplayPolicyKey);
    }

    [Fact]
    public void DriverChangesInOneSessionCannotCountAsAPreset()
    {
        var mixed=new GamePerfSession{DriverTuningKey="Mixed"};
        Assert.False(GameMetricsOverlayService.StampCaptureEvidence(mixed,"policy","Stock",22,2.2));
        Assert.Empty(mixed.SettingsKey);
    }

    [Theory]
    [InlineData(false,false,false,"Unconfirmed")]
    [InlineData(true,false,false,"Stock")]
    [InlineData(false,true,false,"Quiet")]
    [InlineData(false,false,true,"Tuned")]
    [InlineData(true,true,false,"Unconfirmed")]
    [InlineData(false,true,true,"Unconfirmed")]
    public void PresetRequiresOneExplicitChoice(bool stock,bool quiet,bool tuned,string expected) =>
        Assert.Equal(expected,HardwareAndTvService.RequestedPreset(stock,quiet,tuned));

    [Fact]
    public void NonFactorySwitchChecksEventsAndHeat()
    {
        var live=new OverlayLiveSnapshot{SampledAtTick=5000,GpuTemp=42,GpuHotSpot=50};
        var healthy=new TuningHealth.Snapshot{Whea=new(0),DisplayReset=new(0),UnexpectedShutdown=new(0)};
        Assert.Empty(HardwareAndTvService.TuningBlock(healthy,live,5100));
        Assert.NotEmpty(HardwareAndTvService.TuningBlock(healthy,live,8200));
        Assert.NotEmpty(HardwareAndTvService.TuningBlock(healthy with {UnexpectedShutdown=new(1)},live,5100));
        Assert.NotEmpty(HardwareAndTvService.TuningBlock(healthy with {Whea=new(1)},live,5100));
        Assert.NotEmpty(HardwareAndTvService.TuningBlock(healthy with {DisplayReset=new(1)},live,5100));
        live.GpuTemp=96;
        Assert.NotEmpty(HardwareAndTvService.TuningBlock(healthy,live,5100));
    }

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

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(28)]
    public void WarningStillBlocksProfileAfterHistoryPruningAndTwoScoreResets(int laterRuns)
    {
        const string exe = "sample.exe";
        var records = new Dictionary<string, GamePerfRecord> { [exe] = new GamePerfRecord { ExeName = exe } };
        var hot = Run("ignore");
        hot.DriverTuningKey = "B";
        hot.PeakGpuTemp = 104;
        GameMetricsOverlayService.MergeSession(records[exe], hot);
        foreach (var run in new[] { Run("A"), Run("B", true), Run("A"), Run("B", true) })
        {
            run.RecordedGoal = "balanced";
            run.GameplayPolicyKey = "unchanged";
            run.ObservedCap = 120;
            run.DriverTuningKey = run.ReviewLabel;
            run.DriverTuning = "Tuning " + run.ReviewLabel;
            run.PeakGpuTemp = 69;
            run.PeakGpuHotSpot = 82;
            GameMetricsOverlayService.MergeSession(records[exe], run);
        }
        string Review() => Status(records[exe].BenchmarkSessions("game").Reverse().ToArray());
        Assert.Equal("blocked", Review());
        for (int i = 0; i < laterRuns; i++) GameMetricsOverlayService.MergeSession(records[exe], Run());
        Assert.Equal("blocked", Review());
        Assert.True(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 80, () => { }));
        Assert.Equal("blocked", Review());
        GameMetricsOverlayService.MergeSession(records[exe], Run());
        Assert.True(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 82, () => { }));
        Assert.Equal("blocked", Review());
    }

    [Fact]
    public void ScoreResetsKeepLabeledRunsReviewableWithoutCountingThemInTheNewScore()
    {
        const string exe = "example.exe";
        var original = new GamePerfRecord { ExeName = exe };
        var records = new Dictionary<string, GamePerfRecord> { [exe] = original };
        var pins = Enumerable.Range(0, 25).Select(n => Run(n % 2 == 0 ? "A" : "B")).ToArray();
        foreach (var run in pins) GameMetricsOverlayService.MergeSession(original, run);
        var latest = Run();
        GameMetricsOverlayService.MergeSession(original, latest);
        string json = "";
        void Save() => json = JsonSerializer.Serialize(records[exe]);
        Assert.True(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 82, Save));
        var archived = JsonSerializer.Deserialize<GamePerfRecord>(json)!;
        records[exe] = archived;
        Assert.Equal(82, archived.ArchivedBaselineScore);
        Assert.Equal(100, archived.ArchivedBaselineAvgFps);
        Assert.Equal(0, archived.TotalSessions);
        Assert.Empty(archived.Sessions);
        Assert.Equal(pins.Append(latest).Select(s => s.SessionId), archived.BenchmarkSessions("game").Select(s => s.SessionId));

        var next = Run("B", true);
        GameMetricsOverlayService.MergeSession(archived, next);
        Assert.Single(archived.Sessions);
        Assert.Equal(1, archived.TotalSessions);
        Assert.Equal(next.AvgFps, archived.AvgFps);
        Assert.Same(next, archived.BenchmarkSessions("game").Last());
        Assert.Null(GameMetricsOverlayService.SetReviewLabel(archived.BenchmarkSessions("game"), "game",
            pins[0].SessionId, "clear", 98, Save));
        Assert.True(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 90, Save));
        var reloaded = JsonSerializer.Deserialize<GamePerfRecord>(json)!;
        Assert.Equal(pins.Skip(1).Append(next).Select(s => s.SessionId), reloaded.BenchmarkSessions("game").Select(s => s.SessionId));
    }

    [Fact]
    public void ArchiveKeepsRecentHistoryOnceAndRestoresTheWholeRecordOnSaveFailure()
    {
        const string exe = "example.exe";
        var before = new GamePerfRecord { ExeName = exe };
        var records = new Dictionary<string, GamePerfRecord> { [exe] = before };
        var runs = Enumerable.Range(0, 14).Select(i => Run(i is 0 or 13 ? "A" : "")).ToArray();
        foreach (var run in runs) GameMetricsOverlayService.MergeSession(before, run);
        Assert.False(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 83, () => throw new IOException("Full disk")));
        Assert.Same(before, records[exe]);
        Assert.Equal(runs, before.Sessions);
        Assert.Equal(runs.Length, before.TotalSessions);
        Assert.Null(before.ArchivedBaselineScore);
        Assert.True(GameMetricsOverlayService.TryArchiveBaseline(records, exe, 83, () => { }));
        Assert.Equal(runs.TakeLast(10).Prepend(runs[0]), records[exe].BenchmarkSessions("game"));
    }

    [Fact]
    public void ArchivedDisplayEvidenceStaysScopedToTheInstallationAndYieldsToNewerRuns()
    {
        var record = new GamePerfRecord { ArchivedBaselineSessions = [Run("A"), Run("B", true), Run("A"), Run("B", true)] };
        foreach (var run in record.ArchivedBaselineSessions) run.OutputKey = "tv";
        var other = Run();
        other.GameKey = "another-installation";
        GameMetricsOverlayService.MergeSession(record, other);
        string Review()
        {
            var history = record.BenchmarkSessions("game").Reverse().ToArray();
            var (key, source) = GameLearning.DisplayFor("game", null, history.First(), 10000);
            return JsonSerializer.SerializeToElement(GameLearning.Build(history, "installation", "machine", key, 98, source))
                .GetProperty("status").GetString()!;
        }
        Assert.Equal("suggestion", Review());
        GameMetricsOverlayService.MergeSession(record, Run());
        Assert.Equal("incompatible", Review());
    }

    [Fact]
    public void SecondaryDisplayUsesGameOutputDuringPlaybackAndAfterExit()
    {
        var primary=new AvScreen("Monitor",144,500,true,1920,1080,true,"desk","screen","DISPLAY1");
        string desk=GameLearning.Output(primary);
        string tv=GameLearning.Output(primary with {Panel="TV",WindowsId="DISPLAY2"});
        var runs=new[]{Run("A"),Run("B",true),Run("A"),Run("B",true)};
        foreach(var s in runs)s.OutputKey=tv;
        string StatusFor(GameLearning.LiveDisplay? active,bool gameRunning=false)
        {
            var (key,source)=GameLearning.DisplayFor("game",active,runs[0],10000,gameRunning);
            return JsonSerializer.SerializeToElement(GameLearning.Build(runs,"installation","machine",key,98,source))
                .GetProperty("status").GetString()!;
        }
        Assert.Equal("suggestion",StatusFor(new("game",tv,9900)));
        Assert.Equal("suggestion",StatusFor(new("game",tv,9900),true));
        Assert.Equal("incompatible",StatusFor(null,true));
        Assert.Equal("incompatible",StatusFor(new("game",tv,1000),true));
        Assert.Equal("incompatible",StatusFor(new("other",tv,9900),true));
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

    [Theory]
    [InlineData(90,50,48,"edge")]
    [InlineData(89,94,94,"memory")]
    [InlineData(89,95,93,"hotspot")]
    public void RecordedGpuWarningsBlockBothAdviceAndNewLabels(double edge,double hotspot,double memory,string sensor)
    {
        var hot=Run("B",true);
        hot.PeakGpuTemp=edge;
        hot.PeakGpuHotSpot=hotspot;
        hot.PeakGpuMemTemp=memory;
        Assert.Equal("blocked",Status(hot,Run("A"),Run("B",true),Run("A")));
        Assert.Contains(sensor,GameLearning.Quality(hot,98));
        Assert.Contains(sensor,GameRunReport.Describe(hot,null).Assessment);
        bool wrote=false;
        Assert.NotNull(GameMetricsOverlayService.SetReviewLabel([hot],"game",hot.SessionId,"A",98,()=>wrote=true));
        Assert.False(wrote);
        Assert.Equal("B",hot.ReviewLabel);
        hot.PeakGpuTemp=89;
        hot.PeakGpuHotSpot=94;
        hot.PeakGpuMemTemp=93;
        Assert.Empty(GameLearning.Safety(hot,98));
        Assert.Contains("hotspot",GameLearning.Safety(hot,92));
    }

    [Theory]
    [InlineData(0,2.2)]
    [InlineData(22,0)]
    [InlineData(23,2.2)]
    [InlineData(22,2.4)]
    public void AnalysisThresholdsMustBeKnownAndEqualAcrossGroups(double floor,double multiple)
    {
        var a=Run("A");
        var b=Run("B",true);
        b.StutterFloorMs=floor;
        b.StutterMultiplier=multiple;
        Assert.Equal("incompatible",Status(b,a,Run("B",true),Run("A")));
        Assert.Null(GameRunReport.Describe(b,a).LowChange);
        a.StutterFloorMs=floor;
        a.StutterMultiplier=multiple;
        Assert.Equal(floor>0 && multiple>0,GameLearning.Comparable(a,b));
    }

    [Fact]
    public void CaptureUsesObservedGpuPresetAndRejectsMixedPresets()
    {
        var tuned=new GamePerfSession{GpuProfile="Quiet"};
        var quiet=new GamePerfSession();
        Assert.True(GameMetricsOverlayService.StampCaptureEvidence(tuned,"policy","Tuned",18,2.4));
        Assert.True(GameMetricsOverlayService.StampCaptureEvidence(quiet,"policy","Quiet",18,2.4));
        Assert.NotEqual(quiet.SettingsKey,tuned.SettingsKey);
        Assert.Equal("Tuned",tuned.GpuProfile);
        var restored=JsonSerializer.SerializeToElement(tuned).Deserialize<GamePerfSession>()!;
        Assert.Equal(18,restored.StutterFloorMs);
        Assert.Equal(2.4,restored.StutterMultiplier);
        string mixed=GameMetricsOverlayService.MergeReading("Tuned","Quiet");
        var changed=new GamePerfSession();
        Assert.False(GameMetricsOverlayService.StampCaptureEvidence(changed,"policy",mixed,18,2.4));
        Assert.Empty(changed.SettingsKey);
        Assert.Empty(changed.SessionKey);
        Assert.Equal("Mixed",changed.GpuProfile);
    }

    [Fact]
    public void OnlyGenuineLegacyPairsCanUseUnlabelledDeltas()
    {
        static GamePerfSession Old()=>new()
        {
            GameKey="game",WindowSize="1920 × 1080",OutputMode="1920 × 1080 @ 144 Hz",
            CaptureBackend="RTSS",DurationSec=60,SampleSeconds=59,AvgFps=100,Low1Fps=85
        };
        var a=Old();
        var b=Old();
        Assert.Equal(0d,GameRunReport.Describe(b,a).LowChange);
        b.ReviewLabel="ignore";
        Assert.Null(GameRunReport.Describe(b,a).FpsChange);
        Assert.Null(GameRunReport.Describe(a,b).LowChange);
        Assert.Equal("Excluded sample",GameRunReport.Describe(b,a).Assessment);
        b.ReviewLabel="";
        Assert.False(GameMetricsOverlayService.StampCaptureEvidence(b,"Mixed","Stock",22,2.2));
        Assert.Empty(b.SessionKey);
        Assert.Equal(1,b.EvidenceVersion);
        Assert.Equal("Partial sample",GameRunReport.Describe(b,a).Assessment);
        Assert.Null(GameRunReport.Describe(b,a).FpsChange);
        Assert.Null(GameRunReport.Describe(a,b).LowChange);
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
        Assert.Empty(GameLearning.Hardware(hw,[new("Disabled","",22)]));
        Assert.Equal(GameLearning.Hardware(hw,[new("GPU","1",0)]),
            GameLearning.Hardware(hw,[new("Disabled","",22),new("GPU","1",0)]));
        Assert.Empty(GameLearning.Hardware(hw,[new("GPU","1",0),new("Broken","1",43)]));
    }
}
