using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record AvGamePlan(string Mode,string Strategy,string Reason,int TargetFps,string Pacing,
    string Priority,string UnityArguments,bool Unity,string Gpu,bool Allowed)
{
    public GameIntent? Intent {get;init;}
}
public sealed record AvSessionReading(string Key,string State,int Pid,string Display,string Power,string Priority,
    string Pace,DateTime AtUtc,AvProfile? Settings=null,AvScreen? Screen=null,int ObservedCap=0,DateTime ImageStartUtc=default,string ActualPriority="");

public static class GameSessionOptimizer
{
    internal static volatile AvSessionReading? Last;
    private static bool? InspectFlag(System.Text.Json.Nodes.JsonNode? value) =>
        value is System.Text.Json.Nodes.JsonValue scalar && scalar.TryGetValue<bool>(out var result)?result:null;
    internal static bool IsLegacy(System.Text.Json.Nodes.JsonObject? item) =>
        InspectFlag(item?["avLegacy"]) ?? (item?["api"]?.ToString()?.ToLowerInvariant() is "ddraw" or "d3d8" or "d3d9");
    internal static bool IsCompetitive(System.Text.Json.Nodes.JsonObject? item) =>
        InspectFlag(item?["avCompetitive"]) ?? (InspectFlag(item?["isEsports480"])==true);
    internal static bool SharedConflict(System.Text.Json.Nodes.JsonObject? item) =>
        InspectFlag(item?["avConflict"])==true;
    private static readonly Lock PolicyLock=new();
    private static DateTime _modified;
    private static UniversalAutoOptimizerConfig? _global;
    internal static bool Allowed(string name,string file)
    {
        try
        {
            string path=Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","auto-optimizer-config.json");
            if(!File.Exists(path))return true;
            lock(PolicyLock)
            {
                var stamp=File.GetLastWriteTimeUtc(path);
                if(_global==null || stamp!=_modified)
                {
                    _global=JsonSerializer.Deserialize<UniversalAutoOptimizerConfig>(File.ReadAllText(path),UccJson.Web);
                    _modified=stamp;
                }
                return _global is {Enabled:true} && !UniversalAutoOptimizerService.IsGameExcluded(_global,name,Path.GetDirectoryName(file)??"",file);
            }
        }
        catch{return false;}
    }
    public static bool IsUnity(string file)
    {
        string? dir=Path.GetDirectoryName(file);
        return !string.IsNullOrEmpty(dir) && Directory.Exists(Path.Combine(dir,Path.GetFileNameWithoutExtension(file)+"_Data"))
            && File.Exists(Path.Combine(dir,"UnityPlayer.dll"));
    }
    public static (int Width,int Height) PixelSize(AvProfile p,AvScreen screen)
    {
        if(p.UnityDisplay=="1080p")return (1920,1080);
        if(screen.Width>0 && screen.Height>0)return (screen.Width,screen.Height);
        return (0,0);
    }
    public static int SuggestedCap(int hz)=>SuggestedCap((double)hz);
    public static int SuggestedCap(double refresh)
    {
        if(!double.IsFinite(refresh) || refresh is <2 or >1000)return 0;
        int rounded=(int)Math.Round(refresh);
        int safe=rounded switch{120=>116,240=>230,480=>460,_=>Math.Max(1,(int)Math.Floor(refresh*.96))};
        return Math.Min((int)Math.Floor(refresh),safe);
    }
    public static AvGamePlan Build(AvProfile p,AvScreen screen,bool competitive,bool unity,bool enabled,bool hookDisabled,bool legacy,string title="") =>
        BuildForTarget(p,screen,competitive,unity,enabled,hookDisabled,legacy,title,false);
    internal static AvGamePlan BuildForTarget(AvProfile p,AvScreen screen,bool competitive,bool unity,bool enabled,bool hookDisabled,bool legacy,string title,bool sharedConflict)
    {
        if(!p.Valid())throw new InvalidDataException("Invalid game session settings.");
        bool allow=enabled && p.Session!="off";
        var intent=GameIntent.Resolve(p,title,competitive,legacy,unity,screen);
        bool arbitration=sharedConflict && !competitive && p.GameStyle=="auto" && p.Quality=="optimal" && p.Session=="auto";
        bool speed=allow && !arbitration && (p.Session=="responsive" || p.Session=="auto" &&
            (intent.Goal=="high_fps" || p.Quality=="optimal" && intent.Style=="souls"));
        string strategy=!allow?"off":speed?"responsive":"balanced";
        double actual=screen.Refresh;
        int target=p.TargetFps>0?Math.Min((int)Math.Floor(actual),p.TargetFps):legacy?0:SuggestedCap(actual);
        if(intent.TimingLimit>0 && target>0) target=Math.Min(target,intent.TimingLimit);
        string pacing=!allow?"off":hookDisabled?"hook-disabled":!p.PaceSession?"keep":legacy && p.TargetFps==0?"legacy-keep":target==0?"unknown-refresh":"existing-rtss";
        string args=allow && unity ? GameDisplayLaunch.Compose(GameDisplayLaunch.Unity,screen,p,legacy).Arguments : "";
        string reason=!enabled?"excluded-or-disabled":!allow?"manual-off":speed?intent.Style=="souls"?"response-and-pacing":competitive?"competitive":"high-fps":
            arbitration?"shared-profile-conflict":legacy?"preserve-engine-timing":"steady-frame-times";
        return new(screen.Mode,strategy,reason,target,pacing,speed?"AboveNormal if Normal":"keep",args,unity,allow?p.Gpu:"keep",allow){Intent=intent};
    }
    public static string AppendUnityOptions(string args,AvGamePlan plan)
    {
        if(string.IsNullOrEmpty(plan.UnityArguments) || args.Contains("-screen-",StringComparison.OrdinalIgnoreCase)
            || args.Contains("-window-mode",StringComparison.OrdinalIgnoreCase) || args.Contains("-popupwindow",StringComparison.OrdinalIgnoreCase))return args;
        return string.IsNullOrWhiteSpace(args)?plan.UnityArguments:args+" "+plan.UnityArguments;
    }
    internal static bool DisplayEligible(AvScreen display,bool refresh=false) =>
        HardwareAndTvService.DisplayHealth(display.Hz,HardwareAndTvService.DisplayDrivers(refresh))=="ready";
    internal static AvProfile CheckedProfile(AvProfile profile,AvScreen display) =>
        DisplayEligible(display)?CinemaAndSystemService.PowerPolicy(profile,
            System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Offline)
            :profile with {Session="off",Gpu="keep",PaceSession=false};
    internal static AvProfile ProcessPolicy(AvProfile saved,string file,int pid) =>
        saved.Session!="off" && GameCapProfiles.OverrideFor(file,pid) is int temporary ?
            saved with {PaceSession=true,TargetFps=temporary}:saved;

    internal static AvProfile Settings(string file,AvScreen display)
        =>CheckedProfile(CinemaAndSystemService.ActiveGameRules(file,display),display);
    internal static GameDisplayRecipe LaunchDisplay(string file, System.Text.Json.Nodes.JsonObject card)
    {
        var fallback=new GameDisplayRecipe(GameDisplayLaunch.Unknown,"keep","","Unable to verify display settings.");
        try
        {
            if (PcProfileManager.LocalOnly) return fallback.Keep("Display changes are disabled in this session.");
            var display=CinemaAndSystemService.ScreenNow();
            if (display.Simulated || !DisplayEligible(display,true))
                return fallback.Keep("The active display and driver are not ready.");
            var policy=Settings(file,display);
            var plan=GameDisplayLaunch.Preview(card,display,policy);
            if (!plan.Ready) return plan;
            if (Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection(card["name"]?.ToString(),card["dir"]?.ToString()).IsProtected ||
                UniversalPlatformResolver.HasActiveKernelAntiCheat(ActiveProcessSnapshotService.Shared.GetSnapshot(0).Stems))
                return plan.Keep("Anti-cheat protection detected. Game launch settings preserved.");
            return plan;
        }
        catch {return fallback;}
    }
    internal static bool PermitGpu(string file,string name,string? current)
    {
        try
        {
            if(!Allowed(name,file))return false;
            if((current??"").Contains("GpuPreference=2",StringComparison.OrdinalIgnoreCase))return false;
            var p=Settings(file,CinemaAndSystemService.ScreenNow());
            return p.Session!="off" && p.Gpu!="keep" && (p.Gpu=="prefer" || !(current??"").Contains("GpuPreference=",StringComparison.OrdinalIgnoreCase));
        }
        catch{return false;}
    }
}

// RTSS persists profile changes even when they are requested for one session.
internal static class SessionCapRecovery
{
    internal sealed record Entry(string Exe,int Original,int Temporary,string FilePath="");
    internal static string Journal=>Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-recovery","session-cap.json");
    internal static bool Stage(string path,Entry item)
    {
        if(File.Exists(path))return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicJsonStore.WriteJson(path,item,UccJson.Web);
        return JsonSerializer.Deserialize<Entry>(File.ReadAllText(path),UccJson.Web)==item;
    }
    internal static bool Recover(string path,Func<string,int?> read,Func<string,int,int,bool> restore,Func<Entry,bool>? eligible=null)
    {
        try
        {
            if(!File.Exists(path))return true;
            var prior=JsonSerializer.Deserialize<Entry>(File.ReadAllText(path),UccJson.Web);
            if(prior==null || string.IsNullOrWhiteSpace(prior.Exe) || Path.GetFileName(prior.Exe)!=prior.Exe
                || !prior.Exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || prior.Original is <1 or >1000
                || prior.Temporary<1 || prior.Temporary>=prior.Original)return false;
            if(eligible!=null && !eligible(prior))return false;
            var current=read(prior.Exe);
            if(current==null)return false;
            if(current==prior.Temporary && (!restore(prior.Exe,prior.Original,prior.Temporary) ||
                read(prior.Exe)!=prior.Original))return false;
            // Keep a later user or display-sync edit intact.
            File.Delete(path);
            return true;
        }
        catch{return false;}
    }
    internal static bool Recover()=>Recover(Journal,
        exe=>GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(exe,out int value)?value:null,
        (exe,value,expected)=>GameMetricsOverlayService.TryApplyRtssFramerateLimitDirect(exe,value,false,expected),
        entry=>entry.FilePath=="" ? GameCapProfiles.Count(entry.Exe)==1 :
            entry.Exe.Equals(Path.GetFileName(entry.FilePath),StringComparison.OrdinalIgnoreCase) && GameCapProfiles.Unique(entry.FilePath));
}

// One lease per foreground process. On focus loss, restore only settings which are still ours.
internal sealed class GameSessionLease(ProcessRunner runner) : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Power { public uint Version,ControlMask,StateMask; }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetProcessInformation(nint handle,int kind,ref Power value,uint size);
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetProcessInformation(nint handle,int kind,ref Power value,uint size);
    private const int Throttling=4;
    private const uint Speed=1;
    private Power _before,_after;
    private Process? _process;
    private string _file="",_key="",_display="";
    private AvGamePlan? _plan;
    private AvProfile? _settings;
    private AvScreen? _screen;
    private bool _speed,_priority;
    private int _cap,_observed;
    private AvSessionReading? _expected;
    internal string Reason { get; private set; } = "idle";
    internal string Strategy => _plan?.Strategy ?? "";
    internal string ActualPriority { get; private set; } = "";
    // An external reset to Normal is an explicit choice too. A cap retry or focus switch must
    // not reapply the boost to that instance. Include image start time to distinguish PID reuse.
    internal sealed class PriorityOverrides
    {
        private readonly Dictionary<int,DateTime> _manual=new();
        internal (int Pid,DateTime Start)? Find(int pid) => _manual.TryGetValue(pid,out var start)?(pid,start):null;
        internal void Remember((int Pid,DateTime Start) image) => _manual[image.Pid]=image.Start;
        internal void Prune(Func<int,DateTime,bool> stillRunning)
        {
            foreach(var pair in _manual)
                if(!stillRunning(pair.Key,pair.Value))_manual.Remove(pair.Key);
        }
        internal static bool Running(int pid,DateTime start)
        {
            try { using var p=Process.GetProcessById(pid); return !p.HasExited && p.StartTime.ToUniversalTime()==start; }
            catch(ArgumentException){return false;}
            catch(InvalidOperationException){return false;}
            catch(System.ComponentModel.Win32Exception){return true;} // Access denied does not imply exit.
        }
    }
    private readonly PriorityOverrides _priorityOverrides=new();
    internal static bool MayBoost(string strategy, ProcessPriorityClass current, (int Pid,DateTime Start) image,
        (int Pid,DateTime Start)? manual) =>
        strategy=="responsive" && current==ProcessPriorityClass.Normal && image!=manual;
    internal static AvSessionReading Recheck(AvSessionReading expected,bool high,bool priorityOk,bool capOk) =>
        expected with {AtUtc=DateTime.UtcNow,Power=high?expected.Power:"not-verified",
            Priority=priorityOk?expected.Priority:"changed",Pace=capOk?expected.Pace:"unverified-cap",
            ObservedCap=capOk?expected.ObservedCap:0};
    private long _retryAfter;
    private bool _restored=SessionCapRecovery.Recover();
    private void TryRecover()
    {
        if(!_restored && _cap==0 && Environment.TickCount64>=_retryAfter)
        {
            _restored=SessionCapRecovery.Recover();
            if(!_restored)_retryAfter=Environment.TickCount64+15000;
        }
    }
    private static bool ReadPower(Process p,out Power v)
    {
        v=new Power{Version=1};
        return GetProcessInformation(p.Handle,Throttling,ref v,(uint)Marshal.SizeOf<Power>());
    }
    internal void Update(int pid,string file,string name,bool competitive,bool legacy,bool allow,bool sharedConflict=false)
    {
        ActualPriority="";
        string stage="policy";
        try
        {
            if(!allow || pid<=0 || !Path.IsPathFullyQualified(file))
            {Reason="invalid-target";Release();return;}
            if(!GameSessionOptimizer.Allowed(name,file)){Reason="excluded-or-disabled";Release();return;}
            TryRecover();
            stage="display";
            var display=CinemaAndSystemService.ProcessScreen(pid);
            var drivers=HardwareAndTvService.DisplayDrivers();
            if(drivers.Any(d=>d.Code>0 && d.Code!=22))
            {
                GameIncident.ObserveFault(file,drivers);
                Reason="display-driver-fault";
                Release();
                return;
            }
            if(GameIncident.For(file)!=null){Reason="unresolved-incident";Release();return;}
            stage="settings";
            var settings=GameSessionOptimizer.ProcessPolicy(GameSessionOptimizer.Settings(file,display),file,pid);
            var hook=GameMetricsOverlayService.ReadRtssProfileHookEnabled(Path.GetFileName(file));
            var plan=GameSessionOptimizer.BuildForTarget(settings,display,competitive,GameSessionOptimizer.IsUnity(file),true,hook==false,legacy,name,sharedConflict);
            if(!plan.Allowed){Reason=GameSessionOptimizer.DisplayEligible(display)?plan.Reason:"display-not-ready";Release();return;}
            stage="verify";
            if(_process!=null && !_process.HasExited && _process.Id==pid && _file==file && _plan==plan && _screen==display && _settings==settings &&
               (_retryAfter==0 || Environment.TickCount64<_retryAfter))
            {
                if(_expected is {State:"foreground"} last && last.Pid==pid && last.Key==_key)
                {
                    bool high=ReadPower(_process,out var live) && (live.ControlMask&Speed)!=0 && (live.StateMask&Speed)==0;
                    _process.Refresh();
                    ActualPriority=_process.PriorityClass.ToString();
                    bool priorityOk=ActualPriority==last.ActualPriority;
                    if (!priorityOk)
                    {
                        _priorityOverrides.Remember((pid,last.ImageStartUtc));
                        _priority=false;
                    }
                    bool capOk=_observed<=0 || GameCapProfiles.Active(file,pid,_observed);
                    GameSessionOptimizer.Last=Recheck(last,high,priorityOk,capOk) with { ActualPriority=ActualPriority };
                    Reason=priorityOk ? last.Priority=="kept-external"?"external-priority-preserved":"foreground" : "external-priority-preserved";
                }
                return;
            }
            Release();
            _file=file;
            _key=CinemaAndSystemService.AvKey("game",file);
            _display=display.Mode;
            stage="process";
            _process=Process.GetProcessById(pid);
            var process=_process;
            if(!string.Equals(process.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase)){Reason="image-mismatch";Release();return;}
            var image=(pid,process.StartTime.ToUniversalTime());
            _plan=plan;
            _settings=settings;
            _screen=display;
            _retryAfter=0;
            string power="unavailable",priority="unchanged",pace=plan.Pacing;
            stage="power";
            if(ReadPower(process,out _before))
            {
                if((_before.ControlMask&Speed)!=0)power=(_before.StateMask&Speed)!=0?"existing-eco":"existing-high";
                else
                {
                    _after=new Power{Version=1,ControlMask=_before.ControlMask|Speed,StateMask=_before.StateMask&~Speed};
                    _speed=SetProcessInformation(process.Handle,Throttling,ref _after,(uint)Marshal.SizeOf<Power>());
                    power=_speed && ReadPower(process,out var got) && (got.ControlMask&Speed)!=0 && (got.StateMask&Speed)==0?"verified-high":"not-verified";
                }
            }
            stage="priority";
            _priorityOverrides.Prune(PriorityOverrides.Running);
            if(MayBoost(plan.Strategy,process.PriorityClass,image,_priorityOverrides.Find(pid)))
            {
                process.PriorityClass=ProcessPriorityClass.AboveNormal;
                _priority=true;
                process.Refresh();
                priority=process.PriorityClass.ToString();
                if (priority!="AboveNormal")
                {
                    _priority=false;
                    _priorityOverrides.Remember(image);
                    priority="kept-external";
                }
            }
            else if(plan.Strategy=="responsive") priority="kept-external";
            ActualPriority=process.PriorityClass.ToString();
            stage="pacing";
            if(pace=="existing-rtss" && !GameCapProfiles.Unshared(file,pid))pace="shared-or-unknown-profile";
            if(pace=="existing-rtss")
            {
                pace=_restored?"no-eligible-profile":"pending-cap-recovery";
                string exe=Path.GetFileName(file);
                if(_restored && hook==true && ActiveProcessSnapshotService.IsProcessRunning("RTSS") &&
                    GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(exe,out int old) && old is >0 and <=1000)
                {
                    int cap=Math.Min(old,plan.TargetFps);
                    pace="kept-existing";
                    _observed=cap;
                    if(cap!=old)
                    {
                        if(SessionCapRecovery.Stage(SessionCapRecovery.Journal,new(exe,old,cap,file)))
                        {
                            _cap=cap;
                            _restored=false;
                            pace=GameMetricsOverlayService.TryApplyRtssFramerateLimitDirect(exe,cap,false,old)?"verified-cap-"+cap:"unverified-cap";
                        }
                        else pace="pending-cap-recovery";
                    }
                }
            }
            if(pace is "keep" or "legacy-keep" && hook==true && GameCapProfiles.Unshared(file,pid) &&
                ActiveProcessSnapshotService.IsProcessRunning("RTSS") &&
                GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(Path.GetFileName(file),out int present) &&
                present is >0 and <=1000)_observed=present;
            string intendedPace=pace=="unverified-cap" && _cap>0?"verified-cap-"+_cap:pace;
            if(_observed>0 && !GameCapProfiles.Active(file,pid,_observed))pace="unverified-cap";
            if(pace is "no-eligible-profile" or "pending-cap-recovery" or "shared-or-unknown-profile")_retryAfter=Environment.TickCount64+15000;
            _expected=new(_key,"foreground",pid,_display,_speed?"verified-high":power,priority,intendedPace,DateTime.UtcNow,settings,display,
                _observed,image.Item2,ActualPriority);
            Reason=priority=="kept-external"?"external-priority-preserved":"foreground";
            GameSessionOptimizer.Last=_expected with {Power=power,Pace=pace,ObservedCap=pace=="unverified-cap"?0:_observed};
            runner.Log("AV",$"{name} • {_display} • {plan.Strategy} • QoS {power} • priority {priority} • pacing {pace}");
        }
        catch(Exception ex)
        {
            Reason=stage+"-"+(ex is System.ComponentModel.Win32Exception win?"win32-"+win.NativeErrorCode:ex.GetType().Name);
            Release();
            GameSessionOptimizer.Last=new(_key,"unavailable",pid,_display,ex.GetType().Name,"unchanged","unchanged",DateTime.UtcNow);
        }
    }
    public bool Active=>_process!=null && _plan?.Allowed==true;
    public void Release()
    {
        var p=_process;
        if(p==null){TryRecover();return;}
        bool ok=true;
        try
        {
            if(_cap>0)
            {
                _restored=SessionCapRecovery.Recover();
                ok=_restored;
            }
        }
        catch{ok=false;}
        try
        {
            if(_priority && !p.HasExited)
            {
                p.Refresh();
                if (p.PriorityClass==ProcessPriorityClass.AboveNormal) p.PriorityClass=ProcessPriorityClass.Normal;
                else _priorityOverrides.Remember((p.Id,p.StartTime.ToUniversalTime()));
            }
        }
        catch{ok=false;}
        try
        {
            if(_speed && !p.HasExited)
            {
                if(!ReadPower(p,out var current))ok=false;
                else if(current.ControlMask==_after.ControlMask && current.StateMask==_after.StateMask)
                    ok &= SetProcessInformation(p.Handle,Throttling,ref _before,(uint)Marshal.SizeOf<Power>());
            }
        }
        catch{ok=false;}
        GameSessionOptimizer.Last=new(_key,ok?"released":"check-restore",p.Id,_display,"released","released",
            ok?"released":"check-settings",DateTime.UtcNow);
        if(!ok)runner.Log("AV","Session cleanup could not be verified. Check the original profile.");
        p.Dispose();_process=null;_cap=_observed=0;_speed=false;_priority=false;_plan=null;_settings=null;_screen=null;
    }
    public void Dispose()=>Release();
}
