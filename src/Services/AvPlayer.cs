using System.Globalization;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    internal static string? WasapiRoute(string id)
    {
        int pos=id.LastIndexOf('{');
        return pos>=0 && Guid.TryParseExact(id[pos..],"B",out _) && id.Length-pos==38
            ? "wasapi/"+id[pos..] : null;
    }
    public static Dictionary<string,string> AvOptions(AvMedia media,AvScreen display,AvProfile p,CinemaTiming.Fit? alignment,
        bool isGerman,int extraDelay=0,int extraAudio=0)
    {
        if(!p.Valid())throw new InvalidDataException("Profile values outside allowed limits.");
        if(p.Presentation=="software")p=p with {Picture="sdr",Banding="no"};
        static string Num(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
        var options=new Dictionary<string,string>();
        var input=ResolveSignal(media,p);
        if(input.Filter!="")options["vf-add"]=input.Filter;
        bool hdrSource=input.Curve is "smpte2084" or "arib-std-b67" or "pq" or "hlg" || media.DolbyVision;
        if(p.Picture!="player")
        {
            bool expand=p.Picture=="expand" && p.Presentation!="legacy" && display.Hdr==true &&
                !hdrSource && media.Width>0 && input.Curve is "bt.1886" or "bt709" or "srgb" or "iec61966-2-1" or "gamma22" or "gamma28" or "smpte170m";
            bool hdr=p.Presentation!="legacy" && p.Picture!="sdr" && (expand || p.Picture=="hdr" || hdrSource) && display.Hdr==true;
            bool ambiguous=media.Width==0 || media.DolbyVision && media.Transfer!="smpte2084"
                || input.Curve is "unknown" or "" && (media.Primaries is "bt2020" or "smpte431" or "smpte432" || media.Matrix.StartsWith("bt2020",StringComparison.Ordinal)
                    || !media.PixelFormat.StartsWith("yuv",StringComparison.Ordinal)) || display.Hdr==null && hdrSource;
            bool auto=p.Presentation!="legacy" && p.Picture is "auto" or "expand" && ambiguous;
            options["target-colorspace-hint"]=display.Hdr==null||auto?"auto":"yes";
            options["target-prim"]=auto?"auto":hdr?"bt.2020":"bt.709";
            options["target-trc"]=auto?"auto":hdr?"pq":"srgb";
            options["target-peak"]=!auto && hdr && (p.Peak>0 || display.Calibrated)?Num(p.Peak==0?display.Peak:p.Peak):"auto";
            options["inverse-tone-mapping"]=expand&&!auto?"yes":"no";
            options["video-output-levels"]="auto";
        }
        options["gamma"]=Num(p.Gamma);
        options["contrast"]=Num(p.Contrast);
        options["saturation"]=Num(p.Saturation);
        if(p.Banding!="player")options["deband"]=p.Banding=="auto"?
            media.PixelFormat.Contains("10",StringComparison.Ordinal) || media.PixelFormat.Contains("12",StringComparison.Ordinal) || media.Width>=3000 ? "no":"yes":p.Banding;
        if(media.Field is "tt" or "bb" or "tb" or "bt")options["deinterlace"]="yes";
        options["audio-channels"]=p.Layout;
        options["audio-normalize-downmix"]=p.DownmixHeadroom?"yes":"no";
        options["audio-delay"]=Num((p.AudioMs+(double)extraAudio)/1000d);
        bool autoTiming=isGerman && p.Timing=="auto" && alignment?.Reliable==true;
        options["sub-delay"]=Num((extraDelay+(double)(p.Timing=="manual"?p.DelayMs:autoTiming?alignment!.DelayMs:0))/1000);
        options["sub-speed"]=Num(p.Timing=="manual"?p.Speed:autoTiming?alignment!.Speed:1);
        return options;
    }

    internal static string PresentationOptions(AvProfile p, bool vulkan = false)
    {
        if(p.Presentation=="software")
            return "--no-config --profile=fast --vo=gpu --gpu-api=d3d11 --gpu-context=d3d11 --d3d11-warp=yes --gpu-sw=yes --d3d11-flip=no --hwdec=no --interpolation=no --scale=bilinear --cscale=bilinear --video-sync=audio";
        if(p.Picture=="player" && p.Presentation=="auto")return "--video-sync=audio";
        string graphics=vulkan && p.Presentation!="legacy" ? "--gpu-api=vulkan --gpu-context=auto" :
            "--gpu-api=d3d11 --gpu-context=d3d11 --d3d11-flip="+(p.Presentation=="legacy"?"no":"yes");
        return "--vo=gpu-next "+graphics+" --video-sync=audio";
    }

    internal static string PartyOptions(string? file)
    {
        var screen=ScreenNow();
        var outputs=Outputs();
        var key=!string.IsNullOrEmpty(file) && Path.IsPathFullyQualified(file) ? AvKey("film",file) : "film";
        var profile=ActiveRules(key,screen,outputs);
        // Online streams have no trusted source tags before opening. Let
        // gpu-next choose the output from the stream and the connected monitor.
        string colour=profile.Presentation=="software"?" --target-trc=srgb --target-prim=bt.709 --inverse-tone-mapping=no":profile.Picture=="player"?"":" --target-colorspace-hint=auto --target-peak=auto --target-trc=auto --target-prim=auto --inverse-tone-mapping=no";
        string audio=AudioFilter(profile.Dynamics) is {} filter?" --af-add="+filter:"";
        if(outputs.Any(o=>o.Id.Equals(profile.Route,StringComparison.OrdinalIgnoreCase)) && WasapiRoute(profile.Route) is {} route)audio+=" --audio-device="+route;
        return PresentationOptions(profile)+colour+" --audio-normalize-downmix="+(profile.DownmixHeadroom?"yes":"no")+" --audio-channels="+profile.Layout+" --audio-delay="+
            (profile.AudioMs/1000d).ToString(CultureInfo.InvariantCulture)+audio;
    }

    internal static bool NeedsUpscaling(AvMedia media,AvScreen screen) =>
        media.Width>0 && media.Height>0 &&
        Math.Min(screen.Width/(double)media.Width,screen.Height/(double)media.Height)>1.05;

    private static string ShaderPolicy(AvProfile p, AvMedia media, AvScreen screen, string? global)
    {
        if (p.Presentation=="software")return " --glsl-shaders-clr";
        if (p.Scaling=="player")return "";
        bool native=p.Scaling=="native" || !NeedsUpscaling(media,screen);
        var names=new List<string>();
        if(!native && global=="ArtCNN_C4F32" && p.Presentation!="legacy")names.Add("ArtCNN_C4F32.glsl");
        if(!native && global=="FSRCNNX_x2_16-0-4-1")names.Add("FSRCNNX_x2_16-0-4-1.glsl");
        names.AddRange(["KrigBilateral.glsl","SSimDownscaler.glsl"]);
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"mpv","shaders");
        string chain=string.Join(';',names.Where(n=>File.Exists(Path.Combine(dir,n))).Select(n=>"~~/shaders/"+n));
        return (chain.Length==0?" --glsl-shaders-clr":" --glsl-shaders=\""+chain+"\"")+
            (!native && !chain.Contains("CNN",StringComparison.Ordinal)?" --scale=ewa_lanczos":"");
    }
    private static readonly string[] AvProperties=["path","video-params","video-target-params","glsl-shaders","audio-params",
        "audio-out-params","audio-device","sub-delay","sub-speed","current-tracks/sub","frame-drop-count","decoder-frame-drop-count","avsync",
        "target-prim","target-trc","target-colorspace-hint","inverse-tone-mapping","video-output-levels",
        "audio-channels","deinterlace","af","current-vo","gpu-api","d3d11-flip","display-fps","target-peak","deband","display-names","video-sync","current-ao","vo-passes","video-out-params","vf","pause","time-pos","pid","audio-delay","contrast","saturation","gamma","speed","seeking","mute","volume",
        "audio-normalize-downmix","current-tracks/audio","current-tracks/sub2","sid","secondary-sid","sub-visibility","secondary-sub-visibility","d3d11-warp","hwdec"];
    internal static async Task<Dictionary<string,JsonElement>?> ReadLiveAsync(string path)
    {
        var map=await QueryMpvIpcPropertiesAsync(AvProperties,1200);
        if(map==null || !map.TryGetValue(1,out var playing) || playing.ValueKind!=JsonValueKind.String
            || !string.Equals(playing.GetString(),path,StringComparison.OrdinalIgnoreCase))return null;
        var props=new Dictionary<string,JsonElement>();
        foreach(var (n,v) in map)
        {
            if(n<=1 || n>AvProperties.Length || v.ValueKind==JsonValueKind.Undefined)continue;
            if(AvProperties[n-1]=="vo-passes" && v.ValueKind==JsonValueKind.Object)
                props["passes"]=JsonSerializer.SerializeToElement(v.EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.Array)
                    .SelectMany(x=>x.Value.EnumerateArray()).Select(x=>x.TryGetProperty("desc",out var desc)?desc.GetString():"").Distinct().Take(40).ToArray());
            else props[AvProperties[n-1]]=v;
        }
        return props;
    }
    private static bool IsSameTrack(Dictionary<string,JsonElement> props,string? file) =>
        file!=null && props.TryGetValue("current-tracks/sub",out var track) && track.ValueKind==JsonValueKind.Object
        && track.TryGetProperty("external-filename",out var name) && string.Equals(name.GetString(),file,StringComparison.OrdinalIgnoreCase);

    private static bool GermanTrack(Dictionary<string,JsonElement>? props,string? file) =>
        props!=null && (IsSameTrack(props,file) || props.TryGetValue("current-tracks/sub",out var track)
        && track.ValueKind==JsonValueKind.Object && track.TryGetProperty("lang",out var lang) && lang.GetString() is "de" or "deu" or "ger");

    internal static bool MpvOptionMatches(Dictionary<string,JsonElement> props,string key,string expected)
    {
        if(key=="vf-add")
        {
            if(!props.TryGetValue("vf",out var filters) || filters.ValueKind!=JsonValueKind.Array)return false;
            const string prefix="@ucc-input:format=";
            if(!expected.StartsWith(prefix,StringComparison.Ordinal))return false;
            foreach(var filter in filters.EnumerateArray())
            {
                if(filter.ValueKind!=JsonValueKind.Object || !filter.TryGetProperty("label",out var label) ||
                   label.ToString()!="ucc-input" || !filter.TryGetProperty("params",out var options) || options.ValueKind!=JsonValueKind.Object ||
                   filter.TryGetProperty("enabled",out var active) && active.ValueKind!=JsonValueKind.True)continue;
                return expected[prefix.Length..].Split(':').All(x=>
                {
                    var pair=x.Split('=',2);
                    return pair.Length==2 && options.TryGetProperty(pair[0],out var value) && value.ToString()==pair[1];
                });
            }
            return false;
        }
        if(!props.TryGetValue(key,out var v))return false;
        if(v.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return expected==(v.ValueKind==JsonValueKind.True?"yes":"no");
        if(v.ValueKind==JsonValueKind.Number && double.TryParse(expected,NumberStyles.Float,CultureInfo.InvariantCulture,out double n))
            return Math.Abs(v.GetDouble()-n)<0.0001;
        return v.ValueKind==JsonValueKind.String && string.Equals(expected,v.GetString(),StringComparison.OrdinalIgnoreCase);
    }

    private static bool PictureSetting(string k) => k is "target-peak" or "target-prim" or "target-trc" or
        "target-colorspace-hint" or "inverse-tone-mapping" or "contrast" or "saturation" or "gamma" or "deband";

    private static string[] MismatchedOptions(Dictionary<string,JsonElement> props,Dictionary<string,string> expected,
        bool pictureOnly=false) => expected.Where(x=>(!pictureOnly || PictureSetting(x.Key)) &&
            !MpvOptionMatches(props,x.Key,x.Value)).Select(x=>x.Key).ToArray();

    internal static async Task<string> UpdateLiveAsync(string path,Dictionary<string,string> opts,string? expectedSub, bool pictureOnly=false)
    {
        var live=await ReadLiveAsync(path);
        if(live==null)return "player-unavailable";
        bool blocked=false;
        var commands=new List<object[]>();
        if(!pictureOnly && opts.ContainsKey("gamma") && live.TryGetValue("vf",out var filters) && filters.ValueKind==JsonValueKind.Array
            && filters.EnumerateArray().Any(f=>f.TryGetProperty("label",out var label) && label.GetString()=="ucc-input"))
            commands.Add(["vf","remove","@ucc-input"]);
        foreach(var (k,v) in opts)
        {
            if(pictureOnly && !PictureSetting(k))continue;
            if(k.StartsWith("sub-",StringComparison.Ordinal) && expectedSub!=null && !IsSameTrack(live,expectedSub)){blocked=true;continue;}
            if(k=="vf-add")commands.Add(["vf","add",v]);
            else commands.Add(["set_property_string",k,v]);
        }
        if(commands.Count==0)return blocked?"different-track":"nothing-to-apply";
        if(!live.TryGetValue("pid",out var before) || before.ValueKind!=JsonValueKind.Number ||
            !before.TryGetInt32(out int expectedPid) || expectedPid<1)return "player-unavailable";
        var ack=await SendMpvIpcCommandsAsync(commands,1600,expectedPid);
        if(!ack.Ok)return "player-rejected";
        if(blocked)return "different-track";
        var check=await ReadLiveAsync(path);
        if(check==null || !live.TryGetValue("pid",out var pid) ||
            !check.TryGetValue("pid",out var after) || pid.ToString()!=after.ToString())return "player-changed";
        if(expectedSub!=null && opts.Keys.Any(k=>k.StartsWith("sub-",StringComparison.Ordinal)) &&
            !IsSameTrack(check,expectedSub))return "different-track";
        var missed=MismatchedOptions(check,opts,pictureOnly);
        return missed.Length==0?"player-accepted":"not confirmed · "+string.Join(", ",missed);
    }

    private sealed record PlaybackOffsets(string File,int Pid,int Subtitle,int Audio,long Generation,
        string Key,string Stamp,AvProfile Launched,AvScreen Display,AvMedia Media,string? Sidecar,CinemaTiming.Fit? Fit,
        string? ExpectedShaders,string Presentation);
    private static string DeviceSignature(List<AvOutput> devices,string route) =>
        Digest(devices.Where(x=>x.Primary || x.Id.Equals(route,StringComparison.OrdinalIgnoreCase)).Select(x=>new {x.Id,x.Hz,x.Channels,x.Primary}).OrderBy(x=>x.Id));
    private static async Task<bool> ConfirmPausedAsync(string path,int pid,string pipe="ucc-mpv",long generation=0)
    {
        async Task<bool?> Paused()
        {
            if (generation>0 && Interlocked.Read(ref _generation)!=generation)return null;
            var current=await QueryMpvIpcPropertiesAsync(["path","pid","pause"],700,pipe);
            if (current==null || !current.TryGetValue(1,out var playing) || playing.ValueKind!=JsonValueKind.String ||
                !string.Equals(playing.GetString(),path,StringComparison.OrdinalIgnoreCase) ||
                !current.TryGetValue(2,out var player) || player.ValueKind!=JsonValueKind.Number || !player.TryGetInt32(out int id) || id!=pid ||
                !current.TryGetValue(3,out var paused) || paused.ValueKind is not(JsonValueKind.True or JsonValueKind.False))return null;
            return paused.GetBoolean();
        }
        bool? before=await Paused();
        if (before!=false)return before==true;
        var result=await SendMpvIpcCommandsAsync([["set_property","pause",true]],900,pid,pipe,generation);
        return result.Ok && await Paused()==true;
    }

    private static volatile PlaybackOffsets? _currentOffsets;
    private static readonly Lock PlaybackPublication=new();
    private static bool PublishOffsets(PlaybackOffsets offsets)
    {
        lock(PlaybackPublication)
        {
            if(_generation!=offsets.Generation)return false;
            _currentOffsets=offsets;
            return true;
        }
    }
    private static long _generation;
    private async Task FollowPlaybackAsync(string path,AvMedia media,AvScreen prior,string? subtitle,bool measure,int delay,int audio,CinemaTiming.Fit? alignment,string key,int expectedPid,AvProfile launched,Action started,string? expectedShaders,string presentation,MovieScene? scene)
    {
        long mine;
        lock(PlaybackPublication)
        {
            mine=Interlocked.Increment(ref _generation);
            _currentOffsets=null;
        }
        try
        {
            int misses=0;
            bool first=true, retimed=false;
            Task<CinemaTiming.Fit?>? measurement=null;
            async Task<CinemaTiming.Fit?> MeasureSafely()
            {
                try{return await MeasureSidecarAsync(path,media,subtitle,key);}
                catch(Exception ex){_runner.Log("AV","Subtitle measurement failed.",ex.Message,true);return null;}
            }
            string? lastTrack=null;
            var priorDevices=Outputs();
            string selected=DeviceSignature(priorDevices,launched.Route);
            string priorDefault=priorDevices.FirstOrDefault(o=>o.Primary)?.Id??"";
            bool handledLoss=false;
            string stamp=VideoStamp(path);
            bool recorded=false;
            AvProfile verified=launched;
            int attempts=0;
            string attempted="";
            while(mine==Interlocked.Read(ref _generation))
            {
                await Task.Delay(first?650:misses>0?1100:verified.PauseOnDisconnect?650:3200);
                if(mine!=Interlocked.Read(ref _generation))break;
                var read=await QueryMpvIpcPropertiesAsync(["path","current-tracks/sub","pid","display-names","time-pos","pause","audio-device","mute","volume","current-ao"],700);
                if(read==null || !read.TryGetValue(1,out var file)||file.ValueKind!=JsonValueKind.String
                    || !string.Equals(file.GetString(),path,StringComparison.OrdinalIgnoreCase))
                {
                    scene?.Forward(false);
                    if(++misses>=(scene!=null?3:first?30:6))break;
                    continue;
                }
                if(mine!=Interlocked.Read(ref _generation))break;
                if(!read.TryGetValue(3,out var pid) || pid.ValueKind!=JsonValueKind.Number ||
                   !pid.TryGetInt32(out int process) || process!=expectedPid)break;
                if(!recorded && read.TryGetValue(5,out var pos) && pos.ValueKind==JsonValueKind.Number)
                {
                    recorded=true;
                    try{started();}
                    catch(Exception ex){_runner.Log("AV","Playback started but the tracker could not record it.",ex.Message,true);}
                }
                misses=0;
                first=false;
                var now=read.TryGetValue(4,out var windows)?PlaybackScreen(windows):ProcessScreen(process);
                var outputs=scene==null?Outputs():Outputs(new HashSet<int>{process});
                if(scene!=null)
                {
                    bool liveAudio=read.TryGetValue(6,out var pause) && pause.ValueKind==JsonValueKind.False &&
                        read.TryGetValue(7,out var ao) && string.Equals(ao.ToString(),WasapiRoute(scene.Device),StringComparison.OrdinalIgnoreCase) &&
                        read.TryGetValue(8,out var mute) && mute.ValueKind==JsonValueKind.False &&
                        read.TryGetValue(9,out var vol) && vol.ValueKind==JsonValueKind.Number && vol.GetDouble()>0 &&
                        read.TryGetValue(10,out var sink) && sink.ToString()=="wasapi" &&
                        outputs.Any(o=>o.Id==scene.Device && o.InUse && !o.Muted) && scene.MirrorActive(outputs);
                    scene.Forward(liveAudio);
                }
                // Check the route that was playing before looking up the replacement default.
                bool lost=ShouldPauseForLoss(verified,priorDefault,outputs) || scene?.MirrorActive(outputs)==false;
                if (lost)
                {
                    scene?.EndMirror();
                    if (!handledLoss)
                    {
                        handledLoss=await ConfirmPausedAsync(path,process,generation:mine);
                        string recovery=scene?.Mirrored==true?"Reconnect both outputs, close the player and restart the scene.":"Check the output before resuming manually.";
                        _runner.Log("AV",(handledLoss?"Playback paused after the selected output changed. ":
                            "The selected output changed. Player pause was not confirmed. ")+recovery);
                    }
                    continue;
                }
                handledLoss=false;
                var policy=ActiveRules(key,now,outputs);
                if(scene!=null)policy=scene.Override(policy);
                string primary=DeviceSignature(outputs,policy.Route);
                if(measure && subtitle!=null && policy.Timing=="auto")
                {
                    measure=false;
                    measurement=Task.Run(MeasureSafely);
                }
                if(measurement is {IsCompleted:true})
                {
                    // This tick already confirmed the file and process. Re-evaluate the live track.
                    if(mine!=Interlocked.Read(ref _generation))break;
                    alignment=await measurement;
                    measurement=null;
                    lastTrack=null;
                }
                bool switchOutput=now!=prior || selected!=primary;
                string intent=Digest(new {now,primary,policy});
                if(intent!=attempted){attempted=intent;attempts=0;}
                var tracks=new Dictionary<string,JsonElement>();
                if(read.TryGetValue(2,out var track))tracks["current-tracks/sub"]=track;
                string current=track.ValueKind==JsonValueKind.Object && track.TryGetProperty("id",out var t)?t.ToString():"none";
                if(lastTrack!=current || switchOutput && policy.Follow)
                {
                    bool match=policy.Timing=="auto" && IsSameTrack(tracks,subtitle) && alignment?.Reliable==true
                        || policy.Timing=="manual" && GermanTrack(tracks,subtitle);
                    if(match || retimed)
                    {
                        var settings=AvOptions(media,now,match?policy:policy with {Timing="off"},alignment,match,delay,audio);
                        var status=await UpdateLiveAsync(path,new() {["sub-delay"]=settings["sub-delay"],["sub-speed"]=settings["sub-speed"]},
                            match && policy.Timing=="auto"?subtitle:null);
                        _runner.Log("AV",$"German alignment {settings["sub-delay"]} s × {settings["sub-speed"]} • {status}");
                        if(status=="player-accepted"){retimed=match;lastTrack=current;}
                    }
                    else lastTrack=current;
                }
                // Keep the launch identity available even when following display changes is off.
                if(!PublishOffsets(new(path,process,delay,audio,mine,key,stamp,verified,prior,media,subtitle,alignment,expectedShaders,presentation)))break;
                if(policy.Follow && switchOutput && attempts<2)
                {
                    attempts++;
                    var opts=AvOptions(media,now,policy,null,false,delay,audio);
                    opts.Remove("sub-speed");opts.Remove("sub-delay");
                    if(outputs.Any(o=>o.Id.Equals(policy.Route,StringComparison.OrdinalIgnoreCase)) && WasapiRoute(policy.Route) is {} route)opts["audio-device"]=route;
                    else if(policy.Route!="" && policy.PauseOnDisconnect)
                    {
                        bool paused=await ConfirmPausedAsync(path,process,generation:mine);
                        _runner.Log("AV",paused?"Playback paused. The new profile requests an offline device.":"Requested device offline. Pause unconfirmed.");
                        continue;
                    }
                    else
                    {
                        opts["audio-device"]="auto";
                        if(policy.Route!="")_runner.Log("AV","Audio device disconnected. Following the Windows default.");
                    }
                    var status=await UpdateLiveAsync(path,opts,null);
                    _runner.Log("AV",$"{now.Mode} • {now.Hz} Hz • {status}");
                    if(status=="player-accepted")
                    {
                        prior=now;selected=primary;
                        priorDefault=outputs.FirstOrDefault(o=>o.Primary)?.Id??"";
                        // Startup-only options still describe the launched stream.
                        verified=policy with {Dynamics=launched.Dynamics,Presentation=launched.Presentation,
                            Scaling=launched.Scaling,Captions=launched.Captions};
                        if(!PublishOffsets(new(path,process,delay,audio,mine,key,stamp,verified,prior,media,subtitle,alignment,expectedShaders,presentation)))break;
                    }
                }
            }
        }
        catch(Exception ex){_runner.Log("AV","Playback monitor paused • "+ex.GetType().Name);}
        finally
        {
            scene?.EndMirror();
            lock(PlaybackPublication)
                if(_currentOffsets?.Generation==mine)_currentOffsets=null;
        }
    }
}
