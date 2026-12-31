using System.Diagnostics;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed record ExperienceResult(string Key,string Env,string Plan,string Label,DateTime When,double Seconds,
    bool Passed,string Criterion,double? Fps,int? Drops,double? SyncMs,double? P99Ms,double? GpuWatts,
    int Samples,string Output,AvProfile Settings,string Stamp="",string Endpoint="",bool ProfileConfirmed=false,
    string Scope="",int? RendererDrops=null,int? DecoderDrops=null,string Source="",int? LimitFps=null,int? LimitDrops=null,int? LimitSyncMs=null,long? Frames=null,int RequestSeconds=0,string Treatment="");

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock EvidenceLock=new();
    private static readonly SemaphoreSlim BenchmarkLock=new(1,1);
    private static string EvidencePath=>Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","experience-results.json");
    private static string _historyRecovery="";
    private static List<ExperienceResult> ReadEvidence()
    {
        lock(EvidenceLock)
        {
            var value=ReadVerified<List<ExperienceResult>>(EvidencePath,
                list=>list.All(x=>x!=null && !string.IsNullOrEmpty(x.Key) && x.Settings?.Valid()==true),
                ()=>[],out var status);
            if(status!="ready" || _historyRecovery!="recovered")_historyRecovery=status;
            return value;
        }
    }
    internal static string ContentStamp(string file)
    {
        try
        {
            if(!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal)
                || UniversalPlatformResolver.ShouldSkipSleepingStorage(file))return "";
            var info=new FileInfo(file);
            return info.Exists?$"{info.Length}:{info.LastWriteTimeUtc.Ticks}":"";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return "";}
    }
    private static string EndpointStamp(AvOutput? endpoint)=>endpoint==null?"":Digest(new {endpoint.Id,endpoint.Hz,endpoint.Channels});
    private sealed record Tick(int Pid,double Position,int Count,double? Sync,double? P99,double? Watts,string Output,double? Fps=null,string Endpoint="",
        int Decoder=0,bool Confirmed=true,string Scope="",string Track="",string Source="",FrameReading Reading=default,string Treatment="");

    internal static bool MusicFiltersMatch(JsonElement filters,string mode)
    {
        if(filters.ValueKind!=JsonValueKind.Array)return false;
        if(mode=="original")return filters.GetArrayLength()==0;
        if(mode is not ("voice" or "night") || filters.GetArrayLength()!=1)return false;
        var filter=filters[0];
        return filter.ValueKind==JsonValueKind.Object && filter.TryGetProperty("label",out var label) &&
            label.ValueKind==JsonValueKind.String && label.GetString()=="ucc-audio" &&
            (!filter.TryGetProperty("enabled",out var active) || active.ValueKind==JsonValueKind.True) &&
            filter.TryGetProperty("params",out var parameters) && parameters.ValueKind==JsonValueKind.Object &&
            parameters.TryGetProperty("graph",out var graph) && graph.ValueKind==JsonValueKind.String &&
            AudioFilter(mode)=="@ucc-audio:lavfi=["+graph.GetString()+"]";
    }

    private static AvScreen ActiveVideoScreen(Dictionary<string,JsonElement> live)
    {
        if(live.TryGetValue("display-names",out var displays) && displays.ValueKind==JsonValueKind.Array &&
            displays.GetArrayLength()>0)return PlaybackScreen(displays);
        return live.TryGetValue("pid",out var pid) && pid.ValueKind==JsonValueKind.Number &&
            pid.TryGetInt32(out int id)?ProcessScreen(id):ScreenNow();
    }
    internal static bool ShaderMatch(Dictionary<string,JsonElement> props,string? shaders)
    {
        if(shaders==null)return true;
        if(!props.TryGetValue("glsl-shaders",out var list) || list.ValueKind!=JsonValueKind.Array)return false;
        return shaders.Split(';',StringSplitOptions.RemoveEmptyEntries).SequenceEqual(
            list.EnumerateArray().Select(x=>x.ToString().Replace('\\','/')),StringComparer.OrdinalIgnoreCase);
    }
    internal static bool ActiveAudio(Dictionary<string,JsonElement> live) =>
        live.TryGetValue("mute",out var mute) && mute.ValueKind==JsonValueKind.False &&
        live.TryGetValue("volume",out var volume) && volume.ValueKind==JsonValueKind.Number && volume.GetDouble()>0;
    private static string[] VideoIssues(Dictionary<string,JsonElement> live,string key,string stamp,AvProfile profile,AvScreen screen)
    {
        var launch=_currentOffsets;
        if(launch==null || !live.TryGetValue("pid",out var process) || process.ValueKind!=JsonValueKind.Number ||
            !process.TryGetInt32(out int id) || launch.Pid!=id || launch.Key!=key || launch.Stamp!=stamp ||
            launch.Generation!=Interlocked.Read(ref _generation))return ["Launch this title in UCC’s mpv player"];
        List<string> failures=[];
        if(launch.Launched!=profile)failures.Add("Saved settings have changed");
        if(!CaptionsMatch(live,profile.Captions,launch.Sidecar,out string actualCaption))
            failures.Add($"Subtitle choice {profile.Captions} · observed {actualCaption}");
        if(launch.Display!=screen || ActiveVideoScreen(live)!=screen)failures.Add("Display changed");
        bool german=profile.Timing=="manual"?GermanTrack(live,launch.Sidecar):IsSameTrack(live,launch.Sidecar);
        var settings=AvOptions(launch.Media,screen,german?profile:profile with {Timing="off"},
            launch.Fit,german,launch.Subtitle,launch.Audio);
        settings["video-sync"]="audio";
        if(launch.Presentation.Contains("--vo=gpu-next",StringComparison.Ordinal))settings["current-vo"]="gpu-next";
        if(launch.Presentation.Contains("--gpu-api=d3d11",StringComparison.Ordinal))
        {
            settings["gpu-api"]="d3d11";
            settings["d3d11-flip"]=profile.Presentation is "legacy" or "software"?"no":"yes";
            if(profile.Presentation=="software")
            {
                settings["current-vo"]="gpu";
                settings["d3d11-warp"]="yes";
                settings["hwdec"]="no";
            }
        }
        else if(launch.Presentation.Contains("--gpu-api=vulkan",StringComparison.Ordinal))settings["gpu-api"]="vulkan";
        if(!ShaderMatch(live,launch.ExpectedShaders))failures.Add("Shader chain");
        if(!live.TryGetValue("af",out var af) || !MusicFiltersMatch(af,profile.Dynamics))failures.Add("Audio filters");
        if(!settings.ContainsKey("vf-add") && live.TryGetValue("vf",out var filters) &&
           filters.ValueKind==JsonValueKind.Array && filters.EnumerateArray().Any(f=>f.ValueKind==JsonValueKind.Object &&
                f.TryGetProperty("label",out var label) && label.ToString()=="ucc-input"))failures.Add("Obsolete input filter");
        failures.AddRange(MismatchedOptions(live,settings));
        return failures.ToArray();
    }
    internal static string Treatment(AvSessionReading reading)=>Digest(new
    {
        high=reading.Power is "existing-high" or "verified-high",reading.ActualPriority,reading.ObservedCap
    });
    internal static bool GameReadingMatches(AvSessionReading? reading,string key,int pid,AvProfile policy,AvScreen display,
        string file)
    {
        policy=GameSessionOptimizer.ProcessPolicy(policy,file,pid);
        if(policy.Session=="off" || reading is not {State:"foreground",Power:"verified-high" or "existing-high"} ||
            reading.Key!=key || reading.Pid!=pid || reading.Settings!=policy || reading.Screen!=display ||
            (DateTime.UtcNow-reading.AtUtc).TotalSeconds is <0 or >=20 || reading.Priority is not ("AboveNormal" or "unchanged") ||
            reading.ImageStartUtc==default || GameStart.Find(file,default,pid,reading.ImageStartUtc)==null)return false;
        if(!policy.PaceSession)return reading.Pace is "keep" or "hook-disabled";
        if(reading.Pace=="legacy-keep")return policy.TargetFps==0;
        int cap=reading.ObservedCap;
        int bound=policy.TargetFps==0?GameSessionOptimizer.SuggestedCap(display.Refresh):policy.TargetFps;
        return cap>0 && cap<=display.Refresh && cap<=bound &&
            (reading.Pace=="kept-existing" || reading.Pace=="verified-cap-"+cap) &&
            GameCapProfiles.Active(file,pid,cap);
    }
    private static async Task<Tick?> GetTick(string kind,string file,string key,GameMetricsOverlayService metrics,AvProfile profile,
        AvScreen display,string stamp)
    {
        if(kind=="game")
        {
            var s=metrics.GetLiveSnapshot();
            if(!s.IsGameActive || !metrics.Trial.Current(s.Reading) || s.MeasurementTick==0 || s.MeasuredFps<=0 || Environment.TickCount64-s.MeasurementTick>3000 || !MatchingProcesses(file).Contains(s.ActiveProcessId))return null;
            if(!AvCapture.Focused([s.ActiveProcessId]) || ProcessScreen(s.ActiveProcessId)!=display)return null;
            var checkedPolicy=GameSessionOptimizer.CheckedProfile(profile,display);
            var current=GameSessionOptimizer.Last;
            bool confirmed=GameReadingMatches(current,key,s.ActiveProcessId,checkedPolicy,display,file);
            bool temporary=GameCapProfiles.OverrideFor(file,s.ActiveProcessId).HasValue;
            string scope=confirmed?$"Foreground CPU scheduling and RTSS profile only · {current!.Power} · {current.ActualPriority} · {current.Pace}"+
                (current.ObservedCap>0?$" · {current.ObservedCap} FPS":"")+(temporary?" · launch override":""):
                checkedPolicy.Session=="off"?"FPS only · session tuning off":"FPS only · session settings unconfirmed";
            return new(s.ActiveProcessId,s.MeasurementTick/1000d,0,null,null,s.GpuPower,s.ActiveApi,s.MeasuredFps,
                Confirmed:confirmed,Scope:scope,Source:s.FrameSource,Reading:s.Reading,Treatment:confirmed?Treatment(current!):"");
        }
        if(kind=="music")
        {
            var launch=PlayingTrack(key);
            if(launch==null || launch.Settings!=profile || launch.Original!=file)return null;
            string[] audioProps=["pid","path","time-pos","pause","mute","volume","audio-delay","af","current-ao",
                "audio-channels","audio-normalize-downmix","current-tracks/audio","audio-params","audio-out-params","speed","seeking"];
            var liveAudio=await QueryMpvIpcPropertiesAsync(audioProps,900,launch.Pipe);
            if(liveAudio==null || !liveAudio.TryGetValue(1,out var process) || process.ValueKind!=JsonValueKind.Number ||
                !process.TryGetInt32(out int id) || id!=launch.Pid ||
                !liveAudio.TryGetValue(2,out var path) || path.ValueKind!=JsonValueKind.String ||
                !string.Equals(path.GetString(),launch.Source,StringComparison.OrdinalIgnoreCase) ||
                !liveAudio.TryGetValue(3,out var pos) || pos.ValueKind!=JsonValueKind.Number || !pos.TryGetDouble(out double at) ||
                !liveAudio.TryGetValue(4,out var paused) || paused.ValueKind!=JsonValueKind.False ||
                !liveAudio.TryGetValue(5,out var mute) || mute.ValueKind!=JsonValueKind.False ||
                !liveAudio.TryGetValue(6,out var volume) || volume.ValueKind!=JsonValueKind.Number || volume.GetDouble()<=0 ||
                !liveAudio.TryGetValue(7,out var delay) || delay.ValueKind!=JsonValueKind.Number || Math.Abs(delay.GetDouble()*1000-profile.AudioMs)>1 ||
                !liveAudio.TryGetValue(8,out var filters) || !MusicFiltersMatch(filters,profile.Dynamics) ||
                !liveAudio.TryGetValue(9,out var ao) || ao.ValueKind!=JsonValueKind.String || ao.GetString()!="wasapi")
                return null;
            var endpoint=Outputs(new HashSet<int>{id}).FirstOrDefault(o=>o.InUse && !o.Muted && (profile.Route==""?o.Primary:profile.Route==o.Id));
            if (endpoint==null)return null;
            var actual=liveAudio.Where(x=>x.Key>0 && x.Key<=audioProps.Length).ToDictionary(x=>audioProps[x.Key-1],x=>x.Value);
            if(!MpvOptionMatches(actual,"speed","1") || !MpvOptionMatches(actual,"seeking","no") ||
                ReadAudio(actual,profile,endpoint) is not {} sound)return null;
            return new(id,at,0,null,null,null,endpoint.Name,Endpoint:EndpointStamp(endpoint),
                Scope:"Playback, delay and dynamics · "+sound.Label,Track:sound.Track,Source:"mpv · WASAPI");
        }
        var live=await ReadLiveAsync(file);
        if(live==null || !live.TryGetValue("pause",out var pause) || pause.ValueKind!=JsonValueKind.False)return null;
        double? Number(string name)=>live.TryGetValue(name,out var x) && x.ValueKind==JsonValueKind.Number &&
            x.TryGetDouble(out double n) && double.IsFinite(n)?n:null;
        if(Number("pid") is not double pid || Number("time-pos") is not double seconds ||
            Number("frame-drop-count") is not (>=0 and <=int.MaxValue) ||
            Number("decoder-frame-drop-count") is not (>=0 and <=int.MaxValue) || Number("avsync") is not double sync ||
            Number("speed")!=1 || !live.TryGetValue("seeking",out var seeking) || seeking.ValueKind!=JsonValueKind.False ||
            !ActiveAudio(live) || VideoIssues(live,key,stamp,profile,display).Length!=0)return null;
        var sink=Outputs(new HashSet<int>{(int)pid}).FirstOrDefault(o=>o.InUse && !o.Muted && (profile.Route==""?o.Primary:profile.Route==o.Id));
        if (sink==null || ReadAudio(live,profile,sink) is not {} reading)return null;
        string track=CaptionTrack(live)+":"+reading.Track;
        CaptionsMatch(live,profile.Captions,_currentOffsets?.Sidecar,out string sub);
        return new((int)pid,seconds,live["frame-drop-count"].GetInt32(),Math.Abs(sync*1000),null,null,sink.Name,
            Endpoint:EndpointStamp(sink),Decoder:live["decoder-frame-drop-count"].GetInt32(),
            Scope:$"Video, audio filters, A/V clock · {reading.Label} · subtitles {sub} (selection only)",Track:track,Source:"mpv · WASAPI");
    }

    private static async Task<object> CaptureExperience(ExperienceRequest r,GameMetricsOverlayService metrics,string key,
        string file,string env,string stamp,AvProfile profile,AvScreen screen,AvOutput? primary,
        Func<AvScreen,AvOutput?,string> environment,CancellationToken ct)
    {
        static object Error(string message)=>new {ok=false,message};
        if(r.Seconds is <5 or >120 || r.Wait is <0 or >600 || r.MinFps is <0 or >1000 ||
            r.MaxDrops is <0 or >200 || r.MaxSyncMs is <0 or >500 || r.Label is not ("A" or "B"))
            return Error("Check capture limits.");
        if(!await BenchmarkLock.WaitAsync(0,ct))return Error("Another measurement is already armed.");
        try
        {
            if(r.Kind=="game")metrics.Trial.Arm(true);
            var clock=Stopwatch.StartNew();
            double baselineDeadline=r.Wait;
            if(r.Kind=="game" && AvCapture.Focused(MatchingProcesses(file)))baselineDeadline=Math.Max(4,r.Wait);
            Tick? start;
            // The title might open on a different physical display. Bind the actual target once,
            // at the first valid measurement, and keep it fixed throughout the interval.
            var armedScreen=screen;
            var armedPrimary=primary;
            var armedProfile=profile;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                if (r.Kind=="game")
                {
                    int pid=metrics.GetLiveSnapshot().ActiveProcessId;
                    if(pid>0 && AvCapture.Focused([pid]) && MatchingProcesses(file).Contains(pid))screen=ProcessScreen(pid);
                }
                else if (r.Kind!="music" && _currentOffsets?.Key==key && await ReadLiveAsync(file) is {} live)
                    screen=ActiveVideoScreen(live);
                primary=Outputs().FirstOrDefault(o=>o.Primary);
                if (ResolveRules(key,DisplayScope(armedScreen),armedPrimary?.Id??"").Policy!=armedProfile)
                    return Error("The selected settings changed while waiting. Review and re-arm.");
                profile=ResolveRules(key,DisplayScope(screen),primary?.Id??"").Policy;
                if (r.Kind=="music" && (profile!=armedProfile || EndpointStamp(primary)!=EndpointStamp(armedPrimary)))
                    return Error("The music output changed. Review and re-arm.");
                env=environment(screen,primary);
                start=await GetTick(r.Kind,file,key,metrics,profile,screen,stamp);
                if(start!=null)break;
                if(clock.Elapsed.TotalSeconds>=baselineDeadline)return Error(r.Kind=="game"?"No fresh foreground FPS. Start this game with tracking enabled.":
                    r.Kind=="music"?"Play this track here on the selected unmuted output.":
                    "Play this title in UCC’s mpv player at 1× with sound on. Check the live settings before measuring.");
                await Task.Delay(1000,ct);
            }
            if (r.Kind!="music" && !GameSessionOptimizer.DisplayEligible(screen,true))
                return Error("Check the active display or graphics device.");
            var latest=start;
            double? sync=start.Sync;
            var watts=new List<double>();
            long? frames=null;
            double? rate=null,p99=null;
            clock.Restart();
            int samples=0;
            while(clock.Elapsed.TotalSeconds<r.Seconds || (r.Kind=="game" && latest.Reading.Milliseconds-start.Reading.Milliseconds<r.Seconds*1000d-50))
            {
                if(clock.Elapsed.TotalSeconds>r.Seconds+4)return Error("The requested continuous frame interval was unavailable.");
                await Task.Delay(1000,ct);
                if(EndpointStamp(Outputs().FirstOrDefault(o=>o.Primary))!=EndpointStamp(primary) ||
                    ResolveRules(key,DisplayScope(screen),primary?.Id??"").Policy!=profile)
                    return Error("The output or settings changed. No result saved.");
                var tick=await GetTick(r.Kind,file,key,metrics,profile,screen,stamp);
                if(r.Kind=="game")
                {
                    long until=Environment.TickCount64+2500;
                    while(tick!=null && tick.Position==latest.Position && Environment.TickCount64<until)
                    {
                        await Task.Delay(180,ct);
                        tick=await GetTick(r.Kind,file,key,metrics,profile,screen,stamp);
                    }
                }
                if(tick==null || tick.Pid!=start.Pid || tick.Output!=start.Output || tick.Endpoint!=start.Endpoint ||
                    tick.Track!=start.Track || tick.Scope!=start.Scope || tick.Source!=start.Source || tick.Treatment!=start.Treatment ||
                    tick.Count<latest.Count || tick.Decoder<latest.Decoder || tick.Position<=latest.Position ||
                    Math.Abs(tick.Position-start.Position-clock.Elapsed.TotalSeconds)>(r.Kind=="game"?2.9:1.5))
                    return Error("Playback or frame counters changed, stalled or became unavailable. No result saved.");
                latest=tick;
                samples++;
                if(tick.Sync.HasValue)sync=Math.Max(sync??0,tick.Sync.Value);
                if(tick.Watts is >0)watts.Add(tick.Watts.Value);
            }
            double seconds=latest.Position-start.Position;
            if(r.Kind!="game" && (samples<2 || seconds+0.20<r.Seconds))
                return Error("The requested playback interval was incomplete. No result saved.");
            if(r.Kind=="game")
            {
                if(samples<2 || !FrameTrial.Measure(start.Reading,latest.Reading,out long measured,
                    out seconds,out double fpsRaw))return Error("Frame coverage changed or was incomplete. No result saved.");
                rate=fpsRaw;frames=measured;
                p99=metrics.Trial.Percentile(start.Reading,latest.Reading);
            }
            if(r.Kind!="music" && !GameSessionOptimizer.DisplayEligible(screen,true))
                return Error("Graphics device fault during measurement.");
            var now=Outputs().FirstOrDefault(o=>o.Primary);
            var launch=r.Kind=="music"?PlayingTrack(key):null;
            if(r.Kind=="music" && (launch==null || launch.Pid!=start.Pid || launch.Env!=env || launch.Settings!=profile ||
                launch.Stamp!=stamp || TrackStamp(file,launch.Source)!=stamp))
                return Error("The audio source, settings or output changed. Relaunch before testing.");
            if(stamp=="" || (r.Kind!="music" && (r.Kind=="game"?ContentStamp(file):VideoStamp(file))!=stamp) || (r.Kind=="music" && ScreenNow()!=screen) || now?.Id!=primary?.Id || now?.Channels!=primary?.Channels || now?.Hz!=primary?.Hz ||
                ResolveRules(key,DisplayScope(screen),primary?.Id??"").Policy!=profile)
                return Error("Settings or hardware changed during the test.");
            int renderer=latest.Count-start.Count,decoder=latest.Decoder-start.Decoder;
            double? fps=rate==null?null:Math.Round(rate.Value,3);
            int? drops=r.Kind is "film" or "tv"?checked(renderer+decoder):null;
            if(fps is <=0)return Error("No new frames.");
            string criterion=fps!=null?$"Frames / measured seconds ≥ {r.MinFps} FPS":drops!=null?
                $"Renderer + decoder drops ≤ {r.MaxDrops}, peak sampled audio/video clock error ≤ {r.MaxSyncMs} ms":"Advancing WASAPI playback, expected filter and delay, unmuted output" +
                    (launch?.Source!=file?" · local MP3 alternative":"");
            bool passed=rate!=null?FrameTrial.Reaches(rate.Value,r.MinFps):drops==null || drops<=r.MaxDrops && sync<=r.MaxSyncMs;
            var result=new ExperienceResult(key,env,Digest(profile),r.Label,DateTime.UtcNow,Math.Round(seconds,2),passed,
                criterion,fps,drops,sync==null?null:Math.Round(sync.Value,3),p99,
                watts.Count>0?Math.Round(watts.Average(),1):null,samples,start.Output,profile,stamp,start.Endpoint,
                start.Confirmed,start.Scope,drops.HasValue?renderer:null,drops.HasValue?decoder:null,start.Source,
                fps!=null?r.MinFps:null,drops!=null?r.MaxDrops:null,drops!=null?r.MaxSyncMs:null,frames,r.Seconds,start.Treatment);
            ct.ThrowIfCancellationRequested();
            lock(EvidenceLock)
            {
                var history=ReadEvidence();
                if(!CanWriteStore(_historyRecovery))return Error("History unreadable. Check experience-results.json and its .prev backup.");
                history.Insert(0,result);
                AtomicJsonStore.WriteJson(EvidencePath,history.Take(5000).ToArray(),UccJson.Web);
            }
            return new {ok=true,result};
        }
        finally{if(r.Kind=="game")metrics.Trial.Arm(false);BenchmarkLock.Release();}
    }

    internal sealed record LocalIntegration(bool detected,bool wrapper,List<object> artifacts,bool partial,int folders);
    internal static bool LocalFolder(string? path)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\",StringComparison.Ordinal)
            || UniversalPlatformResolver.ShouldSkipSleepingStorage(path))return false;
        try
        {
            for(var d=new DirectoryInfo(path);d!=null;d=d.Parent)
                if(!d.Exists || d.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }
    internal static string? VerifiedRoot(string file,string? folder)
    {
        if(string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))return null;
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return root.Length>3 && Path.GetFullPath(file).StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase) && LocalFolder(root)?root:null;
    }
    internal static LocalIntegration InspectIntegration(string file,string? folder)
    {
        var artifacts=new List<object>();
        bool detected=false,wrapper=false,partial=false;
        int folders=0;
        string? home=Path.GetDirectoryName(file);
        var root=VerifiedRoot(file,folder);
        if(!string.IsNullOrWhiteSpace(folder) && root==null)partial=true;
        foreach(var dir in new[]{home,root}.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(dir==null)continue;
            if(!LocalFolder(dir)){partial=true;continue;}
            folders++;
            foreach(string leaf in new[]{"cream_api.ini","cream_api.ini.off","cream_api.ini.bak","cream_api.dll","cream_api64.dll",
                "steam_api_o.dll","steam_api64_o.dll","dxgi.dll","d3d11.dll","dinput8.dll","winmm.dll","ReShade.ini","SpecialK.ini"})
            {
                try
                {
                    var fi=new FileInfo(Path.Combine(dir,leaf));
                    if(!fi.Exists)continue;
                    if(fi.Attributes.HasFlag(FileAttributes.ReparsePoint)){partial=true;continue;}
                    int? sections=null;
                    if(leaf=="cream_api.ini" && fi.Length<=262144)
                        sections=File.ReadLines(fi.FullName).Count(line=>line.Trim().StartsWith('[') && line.Trim().EndsWith(']'));
                    bool archived=leaf.EndsWith(".off",StringComparison.Ordinal) || leaf.EndsWith(".bak",StringComparison.Ordinal);
                    detected|=!archived && leaf.StartsWith("cream_api",StringComparison.Ordinal);
                    wrapper|=leaf is "dxgi.dll" or "d3d11.dll" or "dinput8.dll" or "winmm.dll";
                    artifacts.Add(new {leaf,location=dir==home?"executable":"root",fi.Length,fi.LastWriteTimeUtc,sections,archived});
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){partial=true;}
            }
        }
        return new(detected,wrapper,artifacts,partial || folders==0,folders);
    }
    private static object InspectLibrary(IEnumerable<ExperienceTitle> games,CancellationToken ct)
    {
        var rows=new List<object>();
        int total=0,detected=0,overlap=0,incomplete=0;
        foreach(var group in games.GroupBy(x=>x.File,StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var game=group.FirstOrDefault(x=>x.Game?["avPrimary"]?.GetValue<bool>()==true)??group.First();
            total++;
            LocalIntegration reading;
            try
            {
                reading=InspectIntegration(game.File,game.Game?["dir"]?.ToString());
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException)
            { reading=new(false,false,[],true,0); }
            if(reading.detected)detected++;
            if(reading.detected && reading.wrapper)overlap++;
            if(reading.partial)incomplete++;
            if(reading.artifacts.Count>0 || reading.partial)
                rows.Add(new {game.Id,game.Title,reading.detected,reading.wrapper,reading.partial,files=reading.artifacts.Count});
        }
        return new {ok=true,total,detected,overlap,incomplete,rows,checkedAt=DateTime.UtcNow};
    }
}

public sealed partial class CompanionSetupService
{
    internal static object InstallerReading()
    {
        var paths=new List<string>();
        foreach(var folder in new[]{Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86})
        {
            string root=Environment.GetFolderPath(folder);
            if(!string.IsNullOrWhiteSpace(root))paths.Add(Path.Combine(root,"CreamInstaller"));
        }
        foreach(string root in Environment.GetLogicalDrives())
        {
            try
            {
                if(UniversalPlatformResolver.ShouldSkipSleepingStorage(root) || new DriveInfo(root).DriveType!=DriveType.Fixed)continue;
                paths.Add(root);
                paths.Add(Path.Combine(root,"CreamInstaller"));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        }
        var found=new List<object>();
        foreach(string root in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if(!CinemaAndSystemService.LocalFolder(root))continue;
                var file=new FileInfo(Path.Combine(root,"CreamInstaller.exe"));
                if(!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                string? version=FileVersionInfo.GetVersionInfo(file.FullName).FileVersion;
                found.Add(new {file.FullName,version,file.LastWriteTimeUtc});
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){ }
        }
        return new {id="creaminstaller",name="CreamInstaller",category="Diagnostics",diagnostic=true,
            installed=found.Count>0,locations=found};
    }
    internal static object[] ToolReadings(string kind)
    {
        string[] wanted=kind=="game"?["rtss","hwinfo","capframex","ludusavi","vortex","heroic","ds4windows","hidhide","openrgb","specialk"]:
            kind=="music"?["mpv","ffmpeg","qobuz","eqapo","hesuvi","voicemeeter","audio_analyzer"]:
            ["mpv","ffmpeg","vlc","mpchc","kodi","jellyfin","eqapo","hesuvi","lgtv"];
        var readings=BuildBuiltInDefs().Where(d=>wanted.Contains(d.Id)).Select(d=>{
            string? path=null,version=null;
            bool running=false;
            try
            {
                path=d.LocateExe();
                if(!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    version=FileVersionInfo.GetVersionInfo(path).FileVersion;
                    foreach(var proc in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
                    {
                        using(proc)
                        try{running|=string.Equals(proc.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase);}
                        catch(Exception){ /* Elevated process. */ }
                    }
                }
            }
            catch(Exception){ /* Tool can disappear during the query. */ }
            return (object)new {d.Id,d.Name,d.Category,installed=File.Exists(path),d.IsCliOnly,running,version};
        }).ToArray();
        return kind=="game"?[InstallerReading(),..readings]:readings;
    }
}
