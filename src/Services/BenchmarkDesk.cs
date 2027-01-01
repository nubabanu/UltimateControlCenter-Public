using System.Diagnostics;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock RecipeLaunchLock=new();
    private static long _lastBenchmarkStart;
    internal static GameStart.Reservation? ReserveBenchmark(string file) => GameStart.Reserve(GameStart.Target(file));

    internal static string BenchmarkBlock(OverlayLiveSnapshot live,long now,bool displayReady,bool incident,bool protectedGame,bool busy)
    {
        if(incident)return "Review the recorded graphics incident and verify cooling before testing.";
        if(!displayReady)return "Display or driver not ready.";
        if(protectedGame)return "Protected game or anti-cheat detected. Use ordinary gameplay.";
        if(busy || live.IsGameActive || !string.IsNullOrWhiteSpace(live.BackgroundGame))
            return "Close running games before starting a benchmark.";
        if(live.SampledAtTick<=0 || now-live.SampledAtTick is <0 or >2500 ||
            live.GpuTemp is not (>0 and <150) || live.GpuHotSpot is not (>0 and <150))
            return "Fresh GPU temperature and hotspot readings are required for an automatic start.";
        if(live.GpuTemp>=80 || live.GpuHotSpot>=90 || live.WheaErrors>0)
            return "GPU readings or hardware events need review. Let the card cool and inspect its cooling.";
        return "";
    }

    internal static string BenchmarkAvailability(bool recording, bool provider, ProcessTableSnapshot processes)
    {
        if (!recording) return "Enable automatic recording before starting this test.";
        if (!provider) return "No frame provider available for this game. Check its RTSS hook or add the game folder and enable PresentMon.";
        if (processes.TotalProcesses <= 0 || processes.Stems.Count == 0)
            return "Could not verify running processes. Retry before launching a test.";
        return "";
    }

    private static object BenchmarkDashboard(IEnumerable<ExperienceTitle> library,GameMetricsOverlayService metrics,CancellationToken ct)
    {
        var items=new List<object>();
        foreach(var group in library.GroupBy(x=>x.File,StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var x=group.FirstOrDefault(y=>y.Game?["avPrimary"]?.GetValue<bool>()==true)??group.First();
            var last=metrics.LastRun(x.File);
            if(last==null)
            {
                items.Add(new {x.Id,x.Title,status="no-data",reason="No foreground frame history for this installation."});
                continue;
            }
            var row=JsonSerializer.SerializeToElement(metrics.Learning(x.File),UccJson.Web);
            items.Add(new {x.Id,x.Title,status=row.GetProperty("status"),reason=row.GetProperty("reason"),
                nextCheck=row.GetProperty("nextCheck"),suggestedGoal=row.GetProperty("suggestedGoal"),
                last.Run.AvgFps,last.Run.Low1Fps,last.Run.P99Ms,last.Run.PeakGpuHotSpot,last.Run.Date});
        }
        return new {ok=true,items,checkedUtc=DateTime.UtcNow};
    }

    internal static string RecipeStamp(string file)
    {
        if(!BenchmarkInventory.TryGetRecipe(file,out var args,out var directory))return "";
        string[] stamps=[ContentStamp(file),ContentStamp(Path.Combine(directory,"Engine.dll")),
            ContentStamp(Path.Combine(directory,"XGame.u")),ContentStamp(Path.Combine(Path.GetDirectoryName(directory)!,"Maps","BR-BridgeOfFate.ut2"))];
        return stamps.Any(string.IsNullOrEmpty)?"":Digest(new {file,stamps,args});
    }

    private static object BenchmarkAction(ExperienceRequest r,ExperienceTitle title,IEnumerable<ExperienceTitle> library,
        GameMetricsOverlayService metrics,bool displayReady,bool incident,GamesCoopAndOverlaysService games,CancellationToken ct)
    {
        string file=title.File;
        if(r.Action=="benchmark-label")
        {
            if(r.Label is "A" or "B" && !r.Confirmed)return new {ok=false,message="Confirm a repeatable scene before labeling gameplay."};
            return metrics.LabelRun(file,r.SessionId,r.Label);
        }

        string Check()
        {
            if(!BenchmarkInventory.TryGetRecipe(file,out _,out _))return "No verified automatic test for this installation.";
            if(PcProfileManager.LocalOnly)return "Automatic launches are disabled in isolated sessions.";
            var snapshot=ActiveProcessSnapshotService.CaptureForLaunch();
            string missing=BenchmarkAvailability(metrics.BenchmarkRecording, metrics.CanRecordBenchmark(file), snapshot);
            if(missing.Length!=0)return missing;
            if(title.Game==null || games.BenchmarkOverridden(title.Game))return "Preserve the launcher, protection or custom launch options. Use ordinary gameplay.";
            if(metrics.LastRun(file) is { } last && GameLearning.Safety(last.Run,last.HotspotWarningC).Length>0)
                return "Last recorded session reported a hardware alert. Check cooling and hardware before testing again.";
            bool busy=snapshot.IsRunning(file) || library.Any(x=>snapshot.IsRunning(x.File));
            bool anti=UniversalPlatformResolver.HasActiveKernelAntiCheat(snapshot.Stems) ||
                Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(title.Title,title.Game?["dir"]?.ToString()).IsProtected;
            return BenchmarkBlock(metrics.GetLiveSnapshot(),Environment.TickCount64,displayReady,incident,anti,busy);
        }
        if(r.Action=="benchmark-review")
        {
            var hardware=BenchmarkInventory.Hardware();
            var learning=metrics.Learning(file);
            return new {ok=true,hardware,learning,route=BenchmarkInventory.Inspect(file),
                autoRecord=metrics.BenchmarkRecording,blocked=Check(),revision=RecipeStamp(file),limits=new {edgeBelowC=80,hotspotBelowC=90,maxSensorAgeMs=2500,minIntervalSeconds=90}};
        }
        if(!r.Confirmed || string.IsNullOrEmpty(r.Revision))
            return new {ok=false,message="Review and confirm this installation first."};
        lock(RecipeLaunchLock)
        {
            if(_lastBenchmarkStart>0 && Environment.TickCount64-_lastBenchmarkStart<90000)
                return new {ok=false,message="Wait 90 seconds between test launches."};
            // Share the ordinary launcher's reservation, including its pre-launch script window.
            using var reservation=ReserveBenchmark(file);
            if(reservation==null)return new {ok=false,message="This game is already starting or its launch path is unavailable."};
            if(r.Revision!=RecipeStamp(file) || !BenchmarkInventory.TryGetRecipe(file,out var arguments,out var directory))
                return new {ok=false,message="Test files changed. Check this installation."};
            string problem=Check();
            if(problem.Length!=0)return new {ok=false,message=problem};
            ct.ThrowIfCancellationRequested();
            var start=new ProcessStartInfo(file){WorkingDirectory=directory,UseShellExecute=false};
            foreach(string arg in arguments)start.ArgumentList.Add(arg);
            try
            {
                using var process=Process.Start(start);
                if(process==null)return new {ok=false,message="The game did not start."};
                _lastBenchmarkStart=Environment.TickCount64;
                return new {ok=true,pid=process.Id,message="Test started. After exit, check whether a foreground sample was captured."};
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            { return new {ok=false,message="The game could not start. Check your installation and permissions."}; }
        }
    }
}
