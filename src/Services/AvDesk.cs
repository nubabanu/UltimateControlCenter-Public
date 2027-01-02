using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock TuneLock=new();
    internal static AvScreen? SelectAvScreen(AvScreen active, AvScreen[] screens, string mode)
    {
        if(mode=="")return active;
        var exact=screens.FirstOrDefault(s=>s.Identity==mode);
        if(exact!=null)return exact;
        // Legacy requests supplied a mode name. Never infer a panel from an ambiguous mode.
        var matches=screens.Where(s=>s.Mode==mode).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    private static string Digest(object data)=>AtomicJsonStore.ComputeSha256Hex(JsonSerializer.SerializeToUtf8Bytes(data,UccJson.Web));
    private static string VersionOf(string key,string mode,string device)
    {
        lock(AvLock)
        {
            var (policy,source,local)=ResolveRules(key,mode,device);
            ReadRules().Removed.TryGetValue(Slot(key,mode,device),out var removed);
            return Digest(new {key,mode,device,policy,source,local,removed});
        }
    }
    private static string? StoreAv(AvRequest request,string key,string mode,string device)
    {
        lock(AvLock)
        {
            if(request.Revision!=VersionOf(key,mode,device))return "Profile changed. Refresh first.";
            string slot=Slot(key,mode,device);
            var rules=ReadRules();
            if(!CanWriteStore(_rulesRecovery))return "Profile store unreadable. Check av-profiles.json and its .prev backup.";
            rules.Profiles.TryGetValue(slot,out var prior);
            if(request.Action=="save" && request.Profile?.Valid()==true)
            {
                if(request.Profile==prior?.Profile)return null;
                rules.Removed.Remove(slot);
                rules.Profiles[slot]=new(request.Profile,prior?.Profile,DateTime.UtcNow);
            }
            else if(request.Action=="undo" && prior?.Previous!=null)
            {
                if(!prior.Previous.Valid())return "The prior settings are invalid. Your current settings have been kept.";
                rules.Profiles[slot]=new(prior.Previous,prior.Profile,DateTime.UtcNow);
            }
            else if(request.Action=="undo" && prior==null && rules.Removed.Remove(slot,out var restore))
                rules.Profiles[slot]=restore;
            else if((request.Action is "reset" or "undo") && prior!=null)
            {
                rules.Removed[slot]=prior;
                rules.Profiles.Remove(slot);
            }
            else return "Invalid profile or no change to undo.";
            SaveRules(rules);
            var saved=ReadRules();
            if(saved.Profiles.GetValueOrDefault(slot)!=rules.Profiles.GetValueOrDefault(slot) ||
                saved.Removed.GetValueOrDefault(slot)!=rules.Removed.GetValueOrDefault(slot))
                return "Saved settings did not match the reviewed change. Refresh and check the profile store.";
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
    internal static int FileTargetFps(int target,double refresh,int timingLimit)
    {
        int fps=target>0 && double.IsFinite(refresh) && refresh is >=2 and <=1000?Math.Min(target,(int)Math.Floor(refresh)):0;
        return timingLimit>0 ? Math.Min(fps>0?fps:GameSessionOptimizer.SuggestedCap(refresh),timingLimit) : fps;
    }
    private static object? GamePlan(JsonObject game,AvScreen screen,AvProfile p,GameOptimizationEngineService tuning,string key,AvRequest request)
    {
        string exe=game["exe"]!.ToString();
        string name=game["name"]!.ToString();
        var intent=GameIntent.Resolve(p,name,GameSessionOptimizer.IsCompetitive(game),GameSessionOptimizer.IsLegacy(game),GameSessionOptimizer.IsUnity(exe),screen);
        // Keep curated and imported profiles ahead of genre heuristics in Auto.
        string quality=p.Quality=="optimal" && intent.Goal!="balanced" &&
            !tuning.HasGameRecipe(name) ? intent.Goal : p.Quality;
        int fps=FileTargetFps(p.TargetFps,screen.Refresh,intent.TimingLimit);
        var tune=new PerGameTuneRequest {
            GameId=key, GameName=name, GameDir=game["dir"]?.ToString()??Path.GetDirectoryName(exe)??"",
            ExeName=Path.GetFileName(exe), Engine=game["engine"]?.ToString()??"", DryRun=true, ZeroBlur=p.ZeroBlur,
            GraphicsByVram=p.Graphics, RawMouse=false, ExclusiveFullscreenVsyncOff=false, SkipIntros=p.SkipIntros,
            IncludeEnginePerf=p.Performance, SyncHdrNits=p.SyncHdr && screen.Hdr==true && (screen.Calibrated || p.Peak>0), QualityMode=quality,
            OverridePeakNits=p.Peak==0?screen.Peak:p.Peak, OverrideFps=fps>0?fps:null,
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
        if(kind is not ("game" or "film") || request.Mode is null or { Length: > 150 }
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
        var ids=MatchingProcesses(film?ProcessRunner.MpvExe:file);
        var live=film && ids.Count>0?await ReadLiveAsync(file):null;
        if(film)ids.RemoveWhere(pid=>live==null || !live.TryGetValue("pid",out var id) || !id.TryGetInt32(out int actual) || actual!=pid);
        var active=live!=null && live.TryGetValue("display-names",out var windows)?PlaybackScreen(windows):
            ids.Count==1?ProcessScreen(ids.First()):ScreenNow();
        var cfg=new HdrGuardAndModUpdaterService(_runner).LoadNitsConfig();
        AvScreen[] preview=[
            new("4K240",240,cfg.Desk32PeakNits,null,3840,2160,false,"","4K","preview"),
            new("FHD480",480,cfg.Desk480PeakNits,null,1920,1080,false,"","FHD","preview"),
            new("TV120",120,cfg.Tv48PeakNits,null,3840,2160,false,"","TV","preview")];
        var connected=ConnectedScreens().Prepend(active).DistinctBy(x=>x.Identity).ToArray();
        var screens=connected.Concat(preview.Where(s=>!connected.Any(d=>s.Mode==d.Mode))).ToArray();
        string mode=request.Mode=="global"?"":request.Mode;
        string key=request.Mode=="global"?kind:titleKey;
        string device=request.Device;
        if(mode=="" && device!="")return Error("Select a display for this endpoint.");
        var selected=SelectAvScreen(active,screens,mode);
        if(selected==null)return Error("Display changed. Select the current output again.");
        if(mode!="")mode=selected.Identity;
        var outputs=Outputs(ids);
        string primary=outputs.FirstOrDefault(x=>x.Primary)?.Id??"";
        if(action=="capture")
        {
            if(ids.Count==0)return Error("Start this title first.");
            if (mode!="" && selected.Identity!=active.Identity)return Error("Choose the active display before sampling.");
            string captureVersion=VersionOf(titleKey,active.Identity,primary);
            string startStamp=film?VideoStamp(file):ContentStamp(file);
            bool Unchanged()=>captureVersion==VersionOf(titleKey,active.Identity,primary) &&
                (Outputs().FirstOrDefault(x=>x.Primary)?.Id??"")==primary &&
                (film?VideoStamp(file):ContentStamp(file))==startStamp &&
                (!film || _currentOffsets?.Key==titleKey);
            return await AvCapture.SampleAsync(ids,request,ct,active,Unchanged,captureVersion,Digest(active),startStamp);
        }
        if(action is "save" or "undo" or "reset")
        {
            if(action=="save" && ((device!="" && outputs.All(o=>!o.Id.Equals(device,StringComparison.OrdinalIgnoreCase))) ||
                (request.Profile?.Route?.Length>0 && outputs.All(o=>!o.Id.Equals(request.Profile.Route,StringComparison.OrdinalIgnoreCase)))))return Error("Output is offline.");
            var error=StoreAv(request,key,mode,device);
            if(error!=null)return Error(error);
        }
        AvProfile profile;
        string source,revision;
        AvPolicyEntry? local;
        lock(AvLock)
        {
            (profile,source,local)=ResolveRules(key,mode,device);
            revision=VersionOf(key,mode,device);
        }
        if(action is "preview" or "apply" or "live" or "restore" or "unity-apply" or "unity-restore" or "unity-keep")
        {
            if(request.Revision!=revision)return Error("Settings changed. Refresh first.");
            if(action is not ("preview" or "restore" or "unity-restore" or "unity-keep") && (selected!=active || device!="" && !primary.Equals(device,StringComparison.OrdinalIgnoreCase)))return Error("Select the active display and default audio device.");
            if(action is not ("preview" or "restore" or "unity-restore" or "unity-keep") && ActiveRules(titleKey,active,outputs)!=profile)
                return Error("A more specific profile takes priority. Select the active display and device.");
        }
        ct.ThrowIfCancellationRequested();
        var media=film?await ProbeAvAsync(file):null;
        string? sub=film?ProfileSidecar(file,profile):null;
        var fit=action=="measure" && media!=null?await MeasureSidecarAsync(file,media,sub,titleKey):KnownTiming(titleKey,file,sub);
        var offsets=_currentOffsets;
        if(!film || offsets==null || !ids.Contains(offsets.Pid) || !string.Equals(offsets.File,file,StringComparison.OrdinalIgnoreCase))offsets=null;
        var options=media!=null?AvOptions(media,selected,profile,fit,sub!=null,offsets?.Subtitle??0,offsets?.Audio??0):null;
        if(options!=null)options["audio-device"]=outputs.Any(o=>o.Id.Equals(profile.Route,StringComparison.OrdinalIgnoreCase))?WasapiRoute(profile.Route)??"auto":"auto";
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
            if(action=="apply" && !GameSessionOptimizer.DisplayEligible(selected,true))return Error("Check display and driver health first.");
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
            launchDisplay=games.PreviewDisplay(game,selected,profile),
            latencyOption=GameIntent.LatencyOption(HardwareAndTvService.DisplayDrivers()),
            unity,
            watcher=NativeAutomationWatchersService.SessionPolicyState(),
            session=GameSessionOptimizer.BuildForTarget(GameSessionOptimizer.CheckedProfile(profile,selected),selected,GameSessionOptimizer.IsCompetitive(game),GameSessionOptimizer.IsUnity(file),
                GameSessionOptimizer.Allowed(game["name"]?.ToString()??"",file),game["avHookOverride"]?.GetValue<bool>()==false,
                GameSessionOptimizer.IsLegacy(game),game["name"]?.ToString()??"",GameSessionOptimizer.SharedConflict(game)),
            sessionReading=reading?.Key==titleKey?reading:null,
            exe=Path.GetFileName(file),engine=game["engine"],hdr=game["hdrStatus"],injections=game["avEvidence"],rtssHookOverride=game["avHookOverride"],
            rtssLimit=game["fpsCap"+selected.Mode],suggested=GameSessionOptimizer.SuggestedCap(selected.Refresh),customRtss=game["hasCustomRtss"],
            recommended=GameOptimizationEngineService.FindOptimizedProfile(game["name"]?.ToString()),
            telemetry=observed?new {snap.LiveFps,snap.Low1Fps,snap.FrameMs,snap.P99Ms,snap.Stutters,snap.SparklineMs}:null};
        string stamp=film?VideoStamp(file):ContentStamp(file);
        var actual=ActiveRules(titleKey,active,outputs);
        bool hasLivePolicy=film ? live!=null && ActiveAudio(live) && MpvOptionMatches(live,"pause","no") &&
            VideoIssues(live,titleKey,stamp,actual,active).Length==0 :
            observed && AvCapture.Focused([snap.ActiveProcessId]) &&
            GameReadingMatches(reading,titleKey,snap.ActiveProcessId,GameSessionOptimizer.CheckedProfile(actual,active),active,file);
        var matrix=screens.SelectMany(panel=>outputs.Select(o=>
        {
            bool here=!panel.Simulated && panel.Identity==active.Identity;
            bool routed=film && actual.Route!="" ? actual.Route.Equals(o.Id,StringComparison.OrdinalIgnoreCase) : o.Primary;
            string sourceEndpoint=here && routed?primary:o.Id;
            var (setting,scope,_)=ResolveRules(titleKey,panel.Identity,sourceEndpoint);
            bool running=here && o.InUse;
            bool verified=stamp!="" && running && !o.Muted && routed && setting==actual && hasLivePolicy &&
                (!film || live!=null && ReadAudio(live,actual,o)!=null);
            return new {panel.Mode,panel.Label,panel.Identity,panel.Simulated,device=o.Id,o.Name,o.Channels,scope,
                proof=Digest(new {schema=2,stamp,titleKey,panel,sourceEndpoint,o.Id,o.Channels,o.Hz,setting}),
                running,verified,sourceEndpoint,o.Muted,
                peak=setting.Peak>0?setting.Peak:panel.Calibrated?panel.Peak:(int?)null,fps=setting.TargetFps,layout=setting.Layout};
        })).ToArray();
        return new {ok=true,active,selected,outputs,profile,local=local!=null,source,revision,screens,matrix,media,
            sidecar=sub!=null,fit,options,signal=media==null?null:ResolveSignal(media,profile),live,status,plan,evidence,running=ids.Count>0,
            effective=ActiveRules(titleKey,active,outputs),titleKey};
    }
}
