using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record AvGamePlan(string Mode,string Strategy,string Reason,int TargetFps,string Pacing,
    string Priority,string UnityArguments,bool Unity,string Gpu,bool Allowed);
public sealed record AvSessionReading(string Key,string State,int Pid,string Display,string Power,string Priority,
    string Pace,DateTime AtUtc);

public static class GameSessionOptimizer
{
    internal static volatile AvSessionReading? Last;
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
        return screen.Mode=="FHD480"?(1920,1080):(3840,2160);
    }
    public static int SuggestedCap(int hz)=>hz switch{120=>116,240=>230,480=>460,_=>Math.Max(1,(int)Math.Floor(hz*.96))};
    public static AvGamePlan Build(AvProfile p,AvScreen screen,bool competitive,bool unity,bool enabled,bool hookDisabled,bool legacy)
    {
        if(!p.Valid())throw new InvalidDataException("Invalid game session settings.");
        bool allow=enabled && p.Session!="off";
        bool speed=allow && (p.Session=="responsive" || p.Session=="auto" && (competitive || p.Quality=="high_fps"));
        string strategy=!allow?"off":speed?"responsive":"balanced";
        int hz=Math.Max(1,screen.Hz);
        int target=p.TargetFps>0?Math.Min(hz,p.TargetFps):SuggestedCap(hz);
        string pacing=!allow?"off":hookDisabled?"hook-disabled":!p.PaceSession?"keep":legacy && p.TargetFps==0?"legacy-keep":"existing-rtss";
        string args="";
        if(allow && unity && p.UnityDisplay!="keep")
        {
            var size=PixelSize(p,screen);
            args=p.UnityDisplay=="borderless"?"-screen-fullscreen 1 -window-mode borderless":
                $"-screen-width {size.Width} -screen-height {size.Height}";
        }
        string reason=!enabled?"excluded-or-disabled":!allow?"manual-off":speed?competitive?"competitive":"high-fps":
            legacy?"preserve-engine-timing":"steady-frame-times";
        return new(screen.Mode,strategy,reason,target,pacing,speed?"AboveNormal if Normal":"keep",args,unity,allow?p.Gpu:"keep",allow);
    }
    public static string AppendUnityOptions(string args,AvGamePlan plan)
    {
        if(string.IsNullOrEmpty(plan.UnityArguments) || args.Contains("-screen-",StringComparison.OrdinalIgnoreCase)
            || args.Contains("-window-mode",StringComparison.OrdinalIgnoreCase) || args.Contains("-popupwindow",StringComparison.OrdinalIgnoreCase))return args;
        return string.IsNullOrWhiteSpace(args)?plan.UnityArguments:args+" "+plan.UnityArguments;
    }
    internal static AvProfile Settings(string file,AvScreen display)
        =>CinemaAndSystemService.ActiveGameRules(file,display);
    internal static string LaunchOptions(string file,string name,string args)
    {
        try
        {
            if(!IsUnity(file) || !Allowed(name,file))return args;
            var display=CinemaAndSystemService.ScreenNow();
            return AppendUnityOptions(args,Build(Settings(file,display),display,false,true,true,false,false));
        }
        catch{return args;}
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
    private bool _speed,_priority;
    private int _priorCap,_cap;
    private static bool ReadPower(Process p,out Power v)
    {
        v=new Power{Version=1};
        return GetProcessInformation(p.Handle,Throttling,ref v,(uint)Marshal.SizeOf<Power>());
    }
    internal void Update(int pid,string file,string name,bool competitive,bool legacy,bool allow)
    {
        try
        {
            if(!allow || pid<=0 || !Path.IsPathFullyQualified(file) || !GameSessionOptimizer.Allowed(name,file))
            {Release();return;}
            var display=CinemaAndSystemService.ScreenNow();
            var settings=GameSessionOptimizer.Settings(file,display);
            var hook=GameMetricsOverlayService.ReadRtssProfileHookEnabled(Path.GetFileName(file));
            var plan=GameSessionOptimizer.Build(settings,display,competitive,GameSessionOptimizer.IsUnity(file),true,hook==false,legacy);
            if(!plan.Allowed){Release();return;}
            if(_process!=null && !_process.HasExited && _process.Id==pid && _file==file && _plan==plan)return;
            Release();
            _file=file;
            _key=CinemaAndSystemService.AvKey("game",file);
            _display=display.Mode;
            _process=Process.GetProcessById(pid);
            var process=_process;
            if(!string.Equals(process.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase)){Release();return;}
            _plan=plan;
            string power="unavailable",priority="unchanged",pace=plan.Pacing;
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
            if(plan.Strategy=="responsive" && process.PriorityClass==ProcessPriorityClass.Normal)
            {
                process.PriorityClass=ProcessPriorityClass.AboveNormal;
                _priority=true;
                priority=process.PriorityClass.ToString();
            }
            if(pace=="existing-rtss")
            {
                pace="no-eligible-profile";
                string exe=Path.GetFileName(file);
                if(hook==true && ActiveProcessSnapshotService.IsProcessRunning("RTSS") &&
                    GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(exe,out int old) && old is >0 and <=1000)
                {
                    int cap=Math.Min(old,plan.TargetFps);
                    pace="kept-existing";
                    if(cap!=old)
                    {
                        _priorCap=old;_cap=cap;
                        pace=GameMetricsOverlayService.TryApplyRtssFramerateLimitDirect(exe,cap,false,old)?"verified-cap-"+cap:"unverified-cap";
                    }
                }
            }
            GameSessionOptimizer.Last=new(_key,"foreground",pid,_display,power,priority,pace,DateTime.UtcNow);
            runner.Log("AV",$"{name} • {_display} • {plan.Strategy} • QoS {power} • priority {priority} • pacing {pace}");
        }
        catch(Exception ex)
        {
            Release();
            GameSessionOptimizer.Last=new(_key,"unavailable",pid,_display,ex.GetType().Name,"unchanged","unchanged",DateTime.UtcNow);
        }
    }
    public bool Active=>_process!=null && _plan?.Allowed==true;
    public void Release()
    {
        var p=_process;
        if(p==null)return;
        bool ok=true;
        try
        {
            if(_cap>0)
            {
                string exe=Path.GetFileName(_file);
                if(!GameMetricsOverlayService.TryGetRtssFramerateLimitDirect(exe,out int now))ok=false;
                else if(now==_cap)ok=GameMetricsOverlayService.TryApplyRtssFramerateLimitDirect(exe,_priorCap,false,_cap);
            }
        }
        catch{ok=false;}
        try
        {
            if(_priority && !p.HasExited && p.PriorityClass==ProcessPriorityClass.AboveNormal)p.PriorityClass=ProcessPriorityClass.Normal;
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
        p.Dispose();_process=null;_cap=0;_speed=false;_priority=false;_plan=null;
    }
    public void Dispose()=>Release();
}
