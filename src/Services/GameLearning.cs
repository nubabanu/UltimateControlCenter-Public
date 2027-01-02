using System.Text.Json;

namespace UltimateControlCenter.Services;

// The keys describe local observations. No device serial, process identifier, account,
// file path or other PC's measurements are exported as a portable preference.
internal static class GameLearning
{
    internal static string Key(params object?[] values) =>
        AtomicJsonStore.ComputeSha256Hex(JsonSerializer.SerializeToUtf8Bytes(values))[..24];

    internal static string Installation(string file)
    {
        if (!Path.IsPathFullyQualified(file) || UniversalPlatformResolver.ShouldSkipSleepingStorage(file)) return "";
        var info = new FileInfo(file);
        return info.Exists && info.Length > 0
            ? Key(CinemaAndSystemService.AvKey("game",file),info.Length,info.LastWriteTimeUtc.Ticks) : "";
    }

    internal static string Hardware(HardwareTierProfile hw,HardwareAndTvService.AdapterState[] adapters)
    {
        adapters=adapters.Where(a=>a.Code!=22).ToArray();
        if (string.IsNullOrWhiteSpace(hw.CpuName) || adapters.Length==0 ||
            adapters.Any(a=>a.Code!=0 || string.IsNullOrWhiteSpace(a.Driver) || string.IsNullOrWhiteSpace(a.Name))) return "";
        return Key(hw.CpuName,hw.CpuThreads,hw.GpuName,hw.VramGb,
            adapters.OrderBy(a=>a.Name,StringComparer.Ordinal).ThenBy(a=>a.Driver,StringComparer.Ordinal).ToArray());
    }

    internal static string Output(AvScreen s) =>
        s.Simulated || s.Refresh<=1 || s.Width<=0 || s.Height<=0 ||
        string.IsNullOrWhiteSpace(s.Panel) && string.IsNullOrWhiteSpace(s.WindowsId)
        ? "" : Key(s.Identity,s.ColorStamp,s.Refresh,s.WindowsId);

    internal static string Goal(AvProfile profile) =>
        profile.Session=="off" ? "quiet" : profile.Quality switch
        { "quality"=>"detail", "high_fps"=>"latency", "balanced"=>"balanced", _=>"auto" };

    internal static bool Known(string? value) => !string.IsNullOrWhiteSpace(value) && value!="Mixed";
    internal static string CoolingAlert(GamePerfSession run,int warning)
    {
        if(run.PeakGpuHotSpot>=Math.Clamp(warning,70,98))return "GPU hotspot warning";
        if(run.PeakGpuTemp>=90)return "GPU edge temperature warning";
        if(run.PeakGpuMemTemp>=94)return "GPU memory temperature warning";
        // The hardware review tier is independent of the configurable live overlay alert.
        return run.PeakGpuHotSpot>=95 ? "GPU hotspot reached the 95 °C hardware review threshold" : "";
    }

    internal static string Safety(GamePerfSession run,int warning)
    {
        if (run.WheaDelta>0) return "Hardware event recorded. Check Windows hardware events before testing again.";
        return CoolingAlert(run,warning) is {Length:>0} alert
            ? alert+". Pause testing and verify cooling before increasing load." : "";
    }

    internal static string Quality(GamePerfSession s,int warning)
    {
        string safety=Safety(s,warning);
        if(safety.Length!=0)return safety;
        if(s.Source!="live" || !Known(s.GameKey) || !Known(s.InstallKey) || !Known(s.HardwareKey) ||
            !Known(s.OutputKey) || !Known(s.SettingsKey) || !Known(s.SessionKey) || !Known(s.WindowSize) ||
            !Known(s.OutputMode) || s.CaptureBackend is not ("RTSS" or "PresentMon") || s.EvidenceReadings<3)
            return "Missing or mixed installation, display, hardware, settings or recorder evidence.";
        if(s.SampleSeconds<30 || s.Frames<1000 || s.DurationSec<=0 ||
            s.SampleSeconds/s.DurationSec is <0.95 or >1.02 || s.AvgFps<=0 || s.Low1Fps<=0 || s.Low01Fps<=0 ||
            s.P50Ms<=0 || s.P90Ms<=0 || s.P95Ms<=0 || s.P99Ms<=0 || s.P999Ms<=0)
            return "Partial capture. Record at least 30 seconds and 1,000 frames with continuous foreground coverage.";
        return "";
    }

    private static object Metrics(GamePerfSession s) => new
    {
        s.AvgFps,s.Low1Fps,s.Low01Fps,s.P50Ms,s.P90Ms,s.P95Ms,s.P99Ms,s.P999Ms,
        s.Stutters,s.StuttersPerMin,s.StutterFloorMs,s.StutterMultiplier,s.StutterThresholdMs,s.StutterEvents,
        s.SampleSeconds,s.DurationSec,s.Frames,
        coveragePct=s.DurationSec>0 ? Math.Round(100*s.SampleSeconds/s.DurationSec,1) : (double?)null,
        s.PeakGpuHotSpot,s.PeakGpuTemp,s.PeakGpuMemTemp,s.PeakCpuTemp,s.WheaDelta,s.AvgGpuUtil,s.AvgGpuPower,
        s.PeakFanRpm,s.PeakFanPct,s.FanRpmAtPeakEdge,s.FanPctAtPeakEdge,
        eventScope="Up to the 32 longest spikes. Seconds are relative to the captured frame stream, excluding gaps."
    };

    private static object Row(GamePerfSession s,int warning)
    {
        string issue=Quality(s,warning);
        string label=s.ReviewLabel??"";
        return new
        {
            id=s.SessionId,s.Date,label,eligible=issue.Length==0,
            reason=issue!="" ? issue : label switch
            {
                "ignore"=>"Excluded from comparison.",
                "A" or "B"=>"Gameplay confirmed by your label.",
                _=>"Scene unknown. Label only comparable gameplay. Ignore menus, loading screens and idle time."
            },
            goal=s.RecordedGoal,s.OutputMode,s.WindowSize,s.CaptureBackend,s.HardwareKey,s.InstallKey,s.OutputKey,
            s.SettingsKey,s.SessionKey,s.EvidenceVersion,s.Scheduling,s.Api,uccGpuPreset=s.GpuProfile,s.DriverTuning,s.DriverFanCurve,s.DriverTuningKey,s.GameplayPolicyKey,s.ObservedCap,metrics=Metrics(s)
        };
    }

    // Only the actual comparison variable (the settings) may differ between A and B.
    internal static bool Comparable(GamePerfSession a, GamePerfSession b) =>
        a.GameKey==b.GameKey && a.InstallKey==b.InstallKey && a.HardwareKey==b.HardwareKey &&
        a.OutputKey==b.OutputKey && a.WindowSize==b.WindowSize && a.OutputMode==b.OutputMode &&
        a.CaptureBackend==b.CaptureBackend && a.Api==b.Api &&
        a.StutterFloorMs is >=8 and <=250 && a.StutterFloorMs==b.StutterFloorMs &&
        a.StutterMultiplier is >=1.1 and <=10 && a.StutterMultiplier==b.StutterMultiplier &&
        Math.Min(a.SampleSeconds,b.SampleSeconds)>=.8*Math.Max(a.SampleSeconds,b.SampleSeconds);

    private static bool Beats(GamePerfSession candidate,GamePerfSession other) =>
        candidate.Low1Fps>=other.Low1Fps*1.05 && candidate.Low01Fps>=other.Low01Fps*.98 &&
        candidate.AvgFps>=other.AvgFps*.98 && candidate.P99Ms<=other.P99Ms*1.02 &&
        candidate.StuttersPerMin<=other.StuttersPerMin+.5;

    internal sealed record LiveDisplay(string GameKey,string OutputKey,long Tick);

    // The foreground game can be on a different monitor from the UCC window or
    // Windows primary. After it exits, keep the context of its last recorded run.
    internal static (string Key,string Source) DisplayFor(string gameKey,LiveDisplay? live,
        GamePerfSession? latest,long now,bool gameRunning=false)
    {
        if(live?.GameKey==gameKey && now-live.Tick is >=0 and <=5500)
            return Known(live.OutputKey)?(live.OutputKey,"foreground game"):("","unverified");
        if(gameRunning)return ("","unverified");
        return latest?.GameKey==gameKey && Known(latest.OutputKey)
            ?(latest.OutputKey,"last recorded game display"):("","unverified");
    }

    internal static object Build(GamePerfSession[] newestFirst,string install,string hardware,string output,int warning,
        string outputSource="recorded")
    {
        var latest=newestFirst.FirstOrDefault();
        var rows=newestFirst.Select(s=>Row(s,warning)).ToArray();
        var accepted=newestFirst.Where(s=>s.ReviewLabel is "A" or "B" && Quality(s,warning)=="").ToArray();
        var a=accepted.FirstOrDefault(s=>s.ReviewLabel=="A");
        var b=accepted.FirstOrDefault(s=>s.ReviewLabel=="B");
        object? comparison=null;
        object? preferredTuning=null;
        object Result(string status,string reason,string nextCheck,string? suggestedGoal=null) => new
        {
            ok=true,status,reason,nextCheck,sessions=rows,baseline=a==null?null:Row(a,warning),comparison,suggestedGoal,preferredTuning,
            metrics=latest==null?null:Metrics(latest), current=new{installKey=install,hardwareKey=hardware,outputKey=output,outputSource},
            scope="Frame timing only. Labels confirm the same gameplay route. The UCC GPU preset cannot confirm driver tuning. In-game graphics, audio and input latency are unverified.",
            rule="Two runs per setting. Require at least 5% better 1% lows, no more than 2% regression in average FPS, 0.1% lows or P99, and at most 0.5 more stutters per minute."
        };
        if(latest==null)return Result("no-data","No matching recorded foreground session.","Record a repeatable gameplay scene.");
        if(Safety(latest,warning) is {Length:>0} alert)return Result("blocked",alert,"Review hardware health before another run.");
        if(a==null || b==null)
            return Result(a==null?"needs-review":"baseline",Quality(latest,warning) is {Length:>0} issue ? issue :
                "Automatic recording cannot distinguish gameplay from a menu.",
                a==null?"Mark a gameplay sample A. Ignore non-gameplay samples.":"Change one setting, repeat the same route and mark B.");
        if(!Comparable(a,b) || a.InstallKey!=install || a.HardwareKey!=hardware || a.OutputKey!=output)
            return Result("incompatible","Build, hardware, output, window, recorder, API, stutter thresholds or duration differ or are unknown.",
                "Repeat A and B on this PC and display with the same stutter floor and multiplier. Keep durations within 20%.");
        bool sameSettings=a.SettingsKey==b.SettingsKey;
        bool betterB=Beats(b,a), betterA=Beats(a,b);
        string verdict=sameSettings?"Same recorded settings":betterB?"B improved frame pacing":betterA?"A improved frame pacing":"No clear winner";
        comparison=new {aId=a.SessionId,bId=b.SessionId,fpsChange=Math.Round(b.AvgFps-a.AvgFps,2),
            lowChange=Math.Round(b.Low1Fps-a.Low1Fps,2),low01Change=Math.Round(b.Low01Fps-a.Low01Fps,2),
            p99ChangeMs=Math.Round(b.P99Ms-a.P99Ms,2),stuttersChange=Math.Round(b.StuttersPerMin-a.StuttersPerMin,2),verdict};
        if(sameSettings || (!betterA && !betterB))
            return Result("inconclusive",verdict,"Change one setting at a time and repeat the same scene.");
        GamePerfSession[] Pair(GamePerfSession r)=>accepted.Where(s=>s.ReviewLabel==r.ReviewLabel &&
            s.SettingsKey==r.SettingsKey && Comparable(s,r)).DistinctBy(s=>s.SessionKey).Take(2).ToArray();
        var winners=Pair(betterB?b:a);
        var others=Pair(betterB?a:b);
        if(winners.Length<2 || others.Length<2 || !winners.All(w=>others.All(o=>Comparable(w,o) && Beats(w,o))))
            return Result("comparison",verdict+". Repeatability not established.","Repeat the same route twice for each setting.");
        if (a.DriverTuningKey!=b.DriverTuningKey)
        {
            if(a.ObservedCap is not (>0 and <=1000) || winners.Concat(others).Any(s=>s.ObservedCap!=a.ObservedCap))
                return Result("incompatible","Different or unverified frame limits.",
                    "Verify the same active RTSS limit throughout each tuning run.");
            if(!Known(a.DriverTuningKey) || !Known(b.DriverTuningKey) ||
                a.DriverTuningKey=="unavailable" || b.DriverTuningKey=="unavailable" ||
                !Known(a.DriverTuning) || !Known(b.DriverTuning) || !Known(a.GameplayPolicyKey) ||
                a.GameplayPolicyKey!=b.GameplayPolicyKey || a.RecordedGoal!=b.RecordedGoal)
                return Result("incompatible","Different driver tuning and game settings, or missing readback.",
                    "Hold game settings constant and verify both tuning readings before comparing.");
            if (winners.Concat(others).Any(s=>s.PeakGpuTemp<=0 || s.PeakGpuHotSpot<=0 || s.WheaDelta>0))
                return Result("needs-review","Missing thermal or stability evidence.",
                    "Verify both edge and hotspot readings before comparing driver profiles.");
            var best=winners[0];
            // A driver profile can survive a hardware change. Treat missing or mixed
            // hardware evidence conservatively and keep the warning in the history.
            if(newestFirst.Any(s=>s.DriverTuningKey==best.DriverTuningKey &&
                (!Known(s.HardwareKey) || s.HardwareKey==best.HardwareKey) && Safety(s,warning)!=""))
                return Result("blocked","A session with the faster tuning recorded a hardware warning.",
                    "Resolve the cooling or stability warning before choosing this profile.");
            preferredTuning=new {label=best.ReviewLabel,best.DriverTuning,best.DriverFanCurve,best.DriverTuningKey};
            return Result("suggestion","Profile "+best.ReviewLabel+" gave better measured pacing on this PC in both repeats.",
                "Verify sustained temperatures and stability. This comparison does not apply driver changes.");
        }
        if(a.RecordedGoal==b.RecordedGoal || winners[0].RecordedGoal is not ("auto" or "balanced" or "detail" or "latency" or "quiet"))
            return Result("comparison",verdict,"The two settings do not identify different goals. Review the saved profiles.");
        return Result("suggestion",verdict+" in both repeated comparisons.",
            "Preview this goal. Keep your overrides and confirm picture quality before saving.",winners[0].RecordedGoal);
    }
}

public sealed partial class GameMetricsOverlayService
{
    private sealed class LearningCapture
    {
        internal string Output="",Install="",Policy="",Goal="",GpuProfile="",TuningKey="",Tuning="",FanCurve="";
        internal int Readings;
        internal int? Cap;
        internal DateTime Start;
    }
    private LearningCapture _learningCapture=new();
    private volatile GameLearning.LiveDisplay? _liveLearningDisplay;

    private void ObserveLearning(string file,AvCapture.Context target)
    {
        var state=_learningCapture;
        try
        {
            if(state.Readings>0 && state.Start!=target.ProcessStart){state.Install="Mixed";return;}
            state.Start=target.ProcessStart;
            var screen=target.Screen;
            string output=GameLearning.Output(screen);
            _liveLearningDisplay=new(_gameKey,output,Environment.TickCount64);
            string installation=GameLearning.Installation(file);
            var active=GameSessionOptimizer.Last;
            if(active?.Pid!=target.Pid || active.ImageStartUtc!=target.ProcessStart || active.Key!=_gameKey)
                active=null;
            var policy=active?.Settings ?? CinemaAndSystemService.ActiveGameRules(file,screen);
            int? cap=active is {State:"foreground",ObservedCap:>0 and <=1000} &&
                (DateTime.UtcNow-active.AtUtc).TotalSeconds is >=0 and <=5 ? active.ObservedCap : null;
            state.Cap=state.Readings==0 || state.Cap==cap ? cap : null;
            if(output=="" || installation=="" || !policy.Valid()){state.Policy="Mixed";return;}
            state.Output=MergeReading(state.Output,output);
            state.Install=MergeReading(state.Install,installation);
            state.Policy=MergeReading(state.Policy,GameLearning.Key(policy,_floorMs,_multiple));
            state.Goal=MergeReading(state.Goal,GameLearning.Goal(policy));
            state.GpuProfile=MergeReading(state.GpuProfile,_hwTv.GetCurrentGpuProfile());
            var driver=GpuTuningReadback.Read();
            state.TuningKey=MergeReading(state.TuningKey,driver==null?"unavailable":GameLearning.Key(driver.Key));
            if(driver!=null)
            {
                state.Tuning=MergeReading(state.Tuning,driver.Profile);
                state.FanCurve=MergeReading(state.FanCurve,driver.FanCurve);
            }
            state.Readings++;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or JsonException or System.Runtime.InteropServices.COMException)
        {state.Policy="Mixed";}
    }

    // Cache only hardware. A display key must be scoped to the game, never the PC.
    private readonly Lock _learningProbeLock=new();
    private long _nextLearningProbe;
    private string _learningHardware="";
    private string LearningHardware()
    {
        lock(_learningProbeLock)
        {
            if(Environment.TickCount64<_nextLearningProbe)return _learningHardware;
            _learningHardware="";
            _nextLearningProbe=Environment.TickCount64+2500;
            string rig=GameLearning.Hardware(_hwTv.GetHardwareTierProfile(),HardwareAndTvService.DisplayDrivers());
            var ram=TuningHealth.Read();
            _learningHardware=rig.Length==0?"":GameLearning.Key(rig,ram.KitId,ram.CurrentMt);
            _nextLearningProbe=Environment.TickCount64+2500;
            return _learningHardware;
        }
    }

    internal static bool StampCaptureEvidence(GamePerfSession session,string policy,string gpuProfile,
        double floorMs,double multiple)
    {
        session.EvidenceVersion=1;
        session.StutterFloorMs=floorMs;
        session.StutterMultiplier=multiple;
        session.GpuProfile=gpuProfile;
        if(!GameLearning.Known(policy) || !GameLearning.Known(gpuProfile))return false;
        if(session.DriverTuningKey=="Mixed")return false;
        session.GameplayPolicyKey=GameLearning.Key(policy,session.UpscalerAndMods,session.ObservedCap);
        session.SettingsKey=GameLearning.Key(session.GameplayPolicyKey,gpuProfile,session.DriverTuningKey);
        return true;
    }

    private void StampLearning(GamePerfSession session)
    {
        var state=_learningCapture;
        session.InstallKey=state.Install;
        session.OutputKey=state.Output;
        session.RecordedGoal=state.Goal;
        session.EvidenceReadings=state.Readings;
        session.ObservedCap=state.Cap;
        session.DriverTuningKey=state.TuningKey;
        session.DriverTuning=state.Tuning;
        session.DriverFanCurve=state.FanCurve;
        if(!StampCaptureEvidence(session,state.Policy,state.GpuProfile,_floorMs,_multiple))return;
        try
        {
            session.HardwareKey=LearningHardware();
            session.SessionKey=GameLearning.Key(session.GameKey,state.Install,session.HardwareKey,state.Output,
                session.SettingsKey,session.CaptureBackend,session.WindowSize,session.SessionId,state.Start);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or System.ComponentModel.Win32Exception){session.HardwareKey="";}
    }

    private void WriteStatsLocked() => AtomicJsonStore.WriteJson(_statsPath,
        _stats.Values.OrderByDescending(v=>v.LastPlayed).ToList(),JsonOpts);

    internal object Learning(string file)
    {
        var key=CinemaAndSystemService.AvKey("game",file);
        GamePerfSession[] history;
        int warning;
        bool foreground;
        GameLearning.LiveDisplay? observed;
        lock(_lock)
        {
            history=_stats.TryGetValue(Path.GetFileName(file),out var record)?
                record.BenchmarkSessions(key).Reverse().ToArray():[];
            warning=_cfg.HotspotWarningC;
            foreground=_latest.IsGameActive && _latest.HudGameKey==key;
            observed=foreground && _cfg.AutoRecordGames?_liveLearningDisplay:null;
        }
        string install="",hardware="";
        // A game can still be open when the user switches to UCC to review it.
        // An unobserved output must not inherit the previous session's display.
        bool running=foreground || history.Length>0 && ActiveProcessSnapshotService.Shared.IsRunning(file,250);
        var (output,source)=GameLearning.DisplayFor(key,observed,history.FirstOrDefault(),Environment.TickCount64,running);
        if(history.Length>0)
        {
            try
            {
                install=GameLearning.Installation(file);
                hardware=LearningHardware();
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or
                ArgumentException or System.ComponentModel.Win32Exception){hardware="";}
        }
        return GameLearning.Build(history,install,hardware,output,warning,source);
    }

    internal static object? SetReviewLabel(IEnumerable<GamePerfSession> sessions,string key,string id,string label,
        int warning,Action persist)
    {
        if(label is not ("A" or "B" or "clear" or "ignore") || string.IsNullOrWhiteSpace(id))
            return new {ok=false,reason="Choose a recorded session and A, B, ignore or clear."};
        var matches=sessions.Where(s=>s.GameKey==key && s.SessionId==id && s.Frames>0).Take(2).ToArray();
        if(matches.Length!=1)return new {ok=false,reason="Recording unavailable or ambiguous. Refresh and retry."};
        var run=matches[0];
        if(label is "A" or "B" && GameLearning.Quality(run,warning) is {Length:>0} issue)
            return new {ok=false,reason=issue};
        string before=run.ReviewLabel;
        run.ReviewLabel=label=="clear"?"":label;
        try {persist();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        {
            run.ReviewLabel=before;
            return new {ok=false,reason="Recording label could not be saved. Check storage and retry."};
        }
        return null;
    }

    internal object LabelRun(string file,string id,string label)
    {
        var key=CinemaAndSystemService.AvKey("game",file);
        lock(_lock)
        {
            if(!_stats.TryGetValue(Path.GetFileName(file),out var record))
                return new {ok=false,reason="No matching recording."};
            var failure=SetReviewLabel(record.BenchmarkSessions(key),key,id,label,_cfg.HotspotWarningC,WriteStatsLocked);
            if(failure!=null)return failure;
        }
        return Learning(file);
    }
}
