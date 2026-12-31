using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock TuneLock=new();
    private static string Digest(object data)=>AtomicJsonStore.ComputeSha256Hex(JsonSerializer.SerializeToUtf8Bytes(data,UccJson.Web));
    private static string VersionOf(string key,string mode,string device)
    {
        var (policy,source,local)=ResolveRules(key,mode,device);
        return Digest(new {key,mode,device,policy,source,local});
    }
    private static string? StoreAv(AvRequest request,string key,string mode,string device)
    {
        lock(AvLock)
        {
            if(request.Revision!=VersionOf(key,mode,device))return "Profile changed. Refresh first.";
            string slot=Slot(key,mode,device);
            var rules=ReadRules();
            rules.Profiles.TryGetValue(slot,out var prior);
            if(request.Action=="save" && request.Profile?.Valid()==true)
                rules.Profiles[slot]=new(request.Profile,prior?.Profile,DateTime.UtcNow);
            else if(request.Action=="undo" && prior?.Previous!=null)
                rules.Profiles[slot]=new(prior.Previous,prior.Profile,DateTime.UtcNow);
            else if(request.Action=="reset" || request.Action=="undo" && prior!=null)
                rules.Profiles.Remove(slot);
            else return "Invalid profile or no change to undo.";
            SaveRules(rules);
            return null;
        }
    }

    private static bool GameMayBeOpen(string file)
    {
        bool open=false;
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
        {
            using(p)
            try
            {
                string? current=p.MainModule?.FileName;
                if(string.IsNullOrEmpty(current) || string.Equals(current,file,StringComparison.OrdinalIgnoreCase))open=true;
            }
            catch(Exception){open=true;}
        }
        return open;
    }
    private static HashSet<int> MatchingProcesses(string file)
    {
        var ids=new HashSet<int>();
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)))
        {
            using(p)
            try {if(string.Equals(p.MainModule?.FileName,file,StringComparison.OrdinalIgnoreCase))ids.Add(p.Id);}
            catch(Exception){ /* Windows can deny access to a protected application. */ }
        }
        return ids;
    }
    public static int RenderPercent(string mode)=>mode switch{"quality"=>67,"balanced"=>58,"performance"=>50,"native"=>100,_=>0};
    public static int SuggestedCap(string mode)=>mode switch{"TV120"=>116,"FHD480"=>460,_=>230};
    private static object? GamePlan(JsonObject game,AvScreen screen,AvProfile p,GameOptimizationEngineService tuning,string key,AvRequest request)
    {
        string exe=game["exe"]!.ToString();
        string name=game["name"]!.ToString();
        var tune=new PerGameTuneRequest {
            GameId=key, GameName=name, GameDir=game["dir"]?.ToString()??Path.GetDirectoryName(exe)??"",
            ExeName=Path.GetFileName(exe), Engine=game["engine"]?.ToString()??"", DryRun=true, ZeroBlur=p.ZeroBlur,
            GraphicsByVram=p.Graphics, RawMouse=false, ExclusiveFullscreenVsyncOff=false, SkipIntros=p.SkipIntros,
            IncludeEnginePerf=p.Performance, SyncHdrNits=p.SyncHdr && screen.Hdr==true, QualityMode=p.Quality,
            OverridePeakNits=p.Peak==0?screen.Peak:p.Peak, OverrideFps=p.TargetFps>0?p.TargetFps:null,
            RenderPercent=RenderPercent(p.Upscale)>0?RenderPercent(p.Upscale):null };
        lock(TuneLock)
        {
            if(request.Action=="restore")
                return new {result=tuning.RevertPerGameTune(key)};
            var preview=tuning.ApplyPerGameTune(tune);
            string token=Digest(new{key,screen,p,preview});
            if(request.Action!="apply")return new {preview,token};
            if(token!=request.Note)return new {preview,token,warning="Settings changed. Review the new preview."};
            tune.DryRun=false;
            return new {preview,result=tuning.ApplyPerGameTune(tune)};
        }
    }

    public async Task<object> AvDeskAsync(AvRequest request,GamesCoopAndOverlaysService games,GameOptimizationEngineService tuning,
        GameMetricsOverlayService metrics,CancellationToken ct)
    {
        static object Error(string message)=>new {ok=false,message};
        string kind=request.Kind;
        string action=request.Action;
        bool film=kind=="film";
        if(kind is not ("game" or "film") || request.Mode is not ("" or "global" or "4K240" or "FHD480" or "TV120")
            || request.Device==null || request.Device.Length>200 || action is not ("inspect" or "save" or "undo" or "reset" or
                "sample" or "measure" or "live" or "preview" or "apply" or "restore" or "capture" or "devices" or "unity-apply" or "unity-restore" or "unity-keep"))
            return Error("Unknown request.");
        if(action=="devices")return new {ok=true,screen=ScreenNow(),outputs=Outputs()};
        ct.ThrowIfCancellationRequested();
        var item=film?GetFilms().FirstOrDefault(f=>f.Id==request.Id):null;
        var game=film?null:games.GetAllGames().FirstOrDefault(g=>g["id"]?.ToString()==request.Id && g["isInstalled"]?.GetValue<bool>()==true);
        string file=item?.FilePath??game?["exe"]?.ToString()??"";
        if(string.IsNullOrEmpty(file) || !Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal)
            || UniversalPlatformResolver.ShouldSkipSleepingStorage(file))return Error("Unavailable or sleeping storage.");
        if(!File.Exists(file))return Error("Source missing.");
        string titleKey=AvKey(kind,file);
        if(action=="sample")
        {
            var sample=film?await ProbeAvAsync(file,true):null;
            return new {ok=true,state=sample?.State??"executable-present",sample,gameEvidence=game?["avEvidence"],signal=sample==null?null:ResolveSignal(sample,new()),titleKey};
        }
        var active=ScreenNow();
        var cfg=new HdrGuardAndModUpdaterService(_runner).LoadNitsConfig();
        AvScreen[] screens=[new("4K240",240,cfg.Desk32PeakNits,null),new("FHD480",480,cfg.Desk480PeakNits,null),new("TV120",120,cfg.Tv48PeakNits,null)];
        string mode=request.Mode=="global"?"":request.Mode;
        string key=request.Mode=="global"?kind:titleKey;
        string device=request.Device;
        if(mode=="" && device!="")return Error("Select a display for this endpoint.");
        var selected=mode=="" || mode==active.Mode?active:screens.First(s=>s.Mode==mode);
        var ids=MatchingProcesses(film?ProcessRunner.MpvExe:file);
        var live=film && ids.Count>0?await ReadLiveAsync(file):null;
        if(film)ids.RemoveWhere(pid=>live==null || !live.TryGetValue("pid",out var id) || !id.TryGetInt32(out int actual) || actual!=pid);
        var outputs=Outputs(ids);
        string primary=outputs.FirstOrDefault(x=>x.Primary)?.Id??"";
        if(action=="capture")
        {
            if(ids.Count==0)return Error("Start this title first.");
            return await AvCapture.SampleAsync(ids,request,ct);
        }
        if(action is "save" or "undo" or "reset")
        {
            if(action=="save" && ((device!="" && outputs.All(o=>o.Id!=device)) ||
                (request.Profile?.Route?.Length>0 && outputs.All(o=>o.Id!=request.Profile.Route))))return Error("Output is offline.");
            var error=StoreAv(request,key,mode,device);
            if(error!=null)return Error(error);
        }
        AvProfile profile;
        string source,revision;
        AvPolicyEntry? local;
        lock(AvLock)
        {
            (profile,source,local)=ResolveRules(key,mode,device);
            revision=Digest(new {key,mode,device,policy=profile,source,local});
        }
        if(action is "preview" or "apply" or "live" or "restore" or "unity-apply" or "unity-restore" or "unity-keep")
        {
            if(request.Revision!=revision)return Error("Settings changed. Refresh first.");
            if(action is not ("preview" or "restore" or "unity-restore" or "unity-keep") && (selected!=active || device!="" && primary!=device))return Error("Select the active display and default audio device.");
            if(action is not ("preview" or "restore" or "unity-restore" or "unity-keep") && ActiveRules(titleKey,active,outputs)!=profile)
                return Error("A more specific profile takes priority. Select the active display and device.");
        }
        ct.ThrowIfCancellationRequested();
        var media=film?await ProbeAvAsync(file):null;
        string? sub=film?GermanSidecar(file):null;
        var fit=action=="measure" && media!=null?await MeasureGermanAsync(file,media):KnownTiming(titleKey,file,sub);
        var offsets=_currentOffsets;
        if(!film || offsets==null || !ids.Contains(offsets.Pid) || !string.Equals(offsets.File,file,StringComparison.OrdinalIgnoreCase))offsets=null;
        var options=media!=null?AvOptions(media,selected,profile,fit,sub!=null,offsets?.Subtitle??0,offsets?.Audio??0):null;
        if(options!=null)options["audio-device"]=outputs.Any(o=>o.Id==profile.Route)?WasapiRoute(profile.Route)??"auto":"auto";
        string? status=null;
        if(action=="live" && options!=null)
        {
            if(ids.Count==0)return Error("Start this title in UCC with mpv first.");
            var hot=new Dictionary<string,string>(options);
            if(profile.Timing=="manual" && !GermanTrack(live,sub) || profile.Timing=="auto" && sub==null)
            {
                hot.Remove("sub-speed");
                hot.Remove("sub-delay");
            }
            status=await UpdateLiveAsync(file,hot,profile.Timing=="auto"?sub:null);
            live=await ReadLiveAsync(file);
            outputs=Outputs(ids);
        }
        object? plan=null;
        if(game!=null && action is "preview" or "apply" or "restore")
        {
            if(action!="preview" && (ids.Count>0 || GameMayBeOpen(file)))return Error("Close this game first.");
            if(action!="restore" && profile.TargetFps>selected.Hz)return Error("FPS exceeds display refresh rate.");
            plan=GamePlan(game,selected,profile,tuning,titleKey,request);
        }
        var snap=metrics.GetLiveSnapshot();
        bool observed=game!=null && ids.Contains(snap.ActiveProcessId) && snap.IsGameActive && string.Equals(Path.GetFileName(snap.ActiveExe),Path.GetFileName(file),StringComparison.OrdinalIgnoreCase);
        UnityProposal? unity=null;
        if(game!=null)
        {
            bool writing=action is "unity-apply" or "unity-restore" or "unity-keep";
            if(writing && (ids.Count>0 || GameMayBeOpen(file)))return Error("Close this game first.");
            try
            {
                unity=UnityResolution.Inspect(file,profile,selected,action,request.Note);
                if(writing && unity==null)return Error("No compatible Unity settings.");
                if(writing)
                {
                    status=unity!.Status;
                    unity=UnityResolution.Inspect(file,profile,selected);
                }
            }
            catch(Exception e) when(!writing && e is IOException or UnauthorizedAccessException or JsonException)
            { status="unavailable-unity-settings"; }
        }
        var reading=GameSessionOptimizer.Last;
        var evidence=game==null?null:new {
            unity,
            watcher=NativeAutomationWatchersService.SessionPolicyState(),
            session=GameSessionOptimizer.Build(profile,selected,game["isEsports480"]?.GetValue<bool>()==true,GameSessionOptimizer.IsUnity(file),
                GameSessionOptimizer.Allowed(game["name"]?.ToString()??"",file),game["avHookOverride"]?.GetValue<bool>()==false,
                game["api"]?.ToString()?.ToLowerInvariant() is "ddraw" or "d3d8" or "d3d9"),
            sessionReading=reading?.Key==titleKey?reading:null,
            exe=Path.GetFileName(file),engine=game["engine"],hdr=game["hdrStatus"],injections=game["avEvidence"],rtssHookOverride=game["avHookOverride"],
            rtssLimit=game["fpsCap"+selected.Mode],suggested=GameSessionOptimizer.SuggestedCap(selected.Hz),customRtss=game["hasCustomRtss"],
            recommended=GameOptimizationEngineService.FindOptimizedProfile(game["name"]?.ToString()),
            telemetry=observed?new {snap.LiveFps,snap.Low1Fps,snap.FrameMs,snap.P99Ms,snap.Stutters,snap.SparklineMs}:null};
        var matrix=screens.SelectMany(panel=>outputs.Select(o=>
        {
            var (setting,scope,_)=ResolveRules(titleKey,panel.Mode,o.Id);
            return new {panel.Mode,o.Name,o.Channels,scope,running=panel.Mode==active.Mode && o.InUse, o.Muted,
                peak=setting.Peak==0?panel.Peak:setting.Peak,fps=setting.TargetFps,layout=setting.Layout};
        })).ToArray();
        return new {ok=true,active,selected,outputs,profile,local=local!=null,source,revision,screens,matrix,media,
            sidecar=sub!=null,fit,options,signal=media==null?null:ResolveSignal(media,profile),live,status,plan,evidence,running=ids.Count>0,
            effective=ActiveRules(titleKey,active,outputs),titleKey};
    }
}
