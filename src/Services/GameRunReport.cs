namespace UltimateControlCenter.Services;

// Report only measured dimensions. Frame submission intervals cannot establish
// native rendering, end-to-end input latency, audio quality or physical flicker.
internal sealed record GameRunReport(GamePerfSession Run, double? CoveragePct, int? PacingScore,
    string Assessment, string NextCheck, int HotspotWarningC, double? FpsChange, double? LowChange)
{
    internal static GameRunReport Describe(GamePerfSession s,GamePerfSession? previous,int hotspotWarningC=98)
    {
        static bool Legacy(GamePerfSession run)=>run.EvidenceVersion==0 && run.EvidenceReadings==0 &&
            string.IsNullOrEmpty(run.SessionKey) && string.IsNullOrEmpty(run.SettingsKey);
        hotspotWarningC=Math.Clamp(hotspotWarningC,70,98);
        double? coverage=s.DurationSec>0 && s.SampleSeconds>0
            ?Math.Round(s.SampleSeconds/s.DurationSec*100,1):null;
        bool enough=coverage is >=80 and <=105 && s.SampleSeconds>=15 && s.AvgFps>0 && s.Low1Fps>0;
        bool compare=enough && previous is {SampleSeconds:>=15, DurationSec:>0, AvgFps:>0, Low1Fps:>0} &&
            s.ReviewLabel!="ignore" && previous.ReviewLabel!="ignore" &&
            previous.SampleSeconds/previous.DurationSec is >=0.8 and <=1.05 &&
            s.OutputMode is not ("" or "Mixed") && s.OutputMode==previous.OutputMode && s.WindowSize is not ("" or "Mixed") && s.WindowSize==previous.WindowSize &&
            s.CaptureBackend==previous.CaptureBackend && s.GameKey!="" && s.GameKey==previous.GameKey;
        if(compare && (!Legacy(s) || !Legacy(previous!)))
            compare=s.ReviewLabel is "A" or "B" && previous!.ReviewLabel is "A" or "B" &&
                s.ReviewLabel!=previous.ReviewLabel && GameLearning.Quality(s,hotspotWarningC)=="" &&
                GameLearning.Quality(previous,hotspotWarningC)=="" && GameLearning.Comparable(s,previous);
        int? score=enough?(int)Math.Clamp(Math.Round(100*s.Low1Fps/s.AvgFps),0,100):null;
        (string label,string check)=s.WheaDelta>0
            ? ("Hardware event observed","Inspect Windows hardware events before tuning.")
            : GameLearning.CoolingAlert(s,hotspotWarningC) is {Length:>0} alert
            ? (alert,"Pause testing and verify cooling, fan operation and temperatures in the graphics driver before increasing load.")
            :s.ReviewLabel=="ignore" ? ("Excluded sample","This recording is excluded from gameplay comparisons.")
            :!enough || !Legacy(s) && GameLearning.Quality(s,hotspotWarningC)!=""
                ? ("Partial sample","Repeat a foreground scene. Check the recorder and frame source before tuning.")
            :!Legacy(s) && s.ReviewLabel is not ("A" or "B")
                ? ("Gameplay unconfirmed","Mark a repeatable gameplay route A or B. Ignore menus, loading screens and idle time.")
            : s.StuttersPerMin>2 || score<75
            ? ("Uneven frame times",s.AvgGpuUtil>=95
                ?"Keep output resolution. Test quality upscaling or lower demanding effects and compare the same scene."
                :"Repeat the same route after loading. Check caps, overlays, background tasks and shader compilation.")
            : ("Steady sample","Preserve these settings as a comparison. Check the in-game resolution and motion in another scene.");
        return new(s,coverage,score,label,check,hotspotWarningC,compare?Math.Round(s.AvgFps-previous!.AvgFps,1):null,
            compare?Math.Round(s.Low1Fps-previous!.Low1Fps,1):null);
    }
}
