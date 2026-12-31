using System.Globalization;
using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    internal static string? WasapiRoute(string id)
    {
        int pos=id.LastIndexOf('{');
        return pos>=0 && Guid.TryParse(id[pos..],out var uuid) ? "wasapi/"+uuid.ToString("B") : null;
    }
    public static Dictionary<string,string> AvOptions(AvMedia media,AvScreen display,AvProfile p,CinemaTiming.Fit? alignment,
        bool isGerman,int extraDelay=0,int extraAudio=0)
    {
        if(!p.Valid())throw new InvalidDataException("Profile values outside allowed limits.");
        static string Num(double n)=>n.ToString("0.######",CultureInfo.InvariantCulture);
        var options=new Dictionary<string,string>();
        var input=ResolveSignal(media,p);
        if(input.Filter!="")options["vf-add"]=input.Filter;
        bool hdrSource=input.Curve is "smpte2084" or "arib-std-b67" or "pq" or "hlg" || media.DolbyVision;
        if(p.Picture!="player")
        {
            bool hdr=p.Picture!="sdr" && (p.Picture=="hdr" || hdrSource) && display.Hdr==true;
            bool ambiguous=media.Width==0 || media.DolbyVision && media.Transfer!="smpte2084"
                || input.Curve is "unknown" or "" && (media.Primaries is "bt2020" or "smpte431" or "smpte432" || media.Matrix.StartsWith("bt2020",StringComparison.Ordinal)
                    || !media.PixelFormat.StartsWith("yuv",StringComparison.Ordinal)) || display.Hdr==null && hdrSource;
            bool auto=p.Picture=="auto" && ambiguous;
            options["target-colorspace-hint"]="yes";
            options["target-prim"]=auto?"auto":hdr?"bt.2020":"bt.709";
            options["target-trc"]=auto?"auto":hdr?"pq":"srgb";
            options["target-peak"]=!auto && hdr?Num(p.Peak==0?display.Peak:p.Peak):"auto";
            options["inverse-tone-mapping"]="no";
            options["video-output-levels"]="auto";
        }
        options["gamma"]=Num(p.Gamma);
        options["contrast"]=Num(p.Contrast);
        options["saturation"]=Num(p.Saturation);
        if(p.Banding!="player")options["deband"]=p.Banding=="auto"?
            media.PixelFormat.Contains("10",StringComparison.Ordinal) || media.PixelFormat.Contains("12",StringComparison.Ordinal) || media.Width>=3000 ? "no":"yes":p.Banding;
        if(media.Field is "tt" or "bb" or "tb" or "bt")options["deinterlace"]="yes";
        options["audio-channels"]=p.Layout;
        options["audio-delay"]=Num((p.AudioMs+(double)extraAudio)/1000d);
        bool autoTiming=isGerman && p.Timing=="auto" && alignment?.Reliable==true;
        options["sub-delay"]=Num((extraDelay+(double)(p.Timing=="manual"?p.DelayMs:autoTiming?alignment!.DelayMs:0))/1000);
        options["sub-speed"]=Num(p.Timing=="manual"?p.Speed:autoTiming?alignment!.Speed:1);
        return options;
    }

    private static string ShaderPolicy(AvProfile p, AvMedia media, AvScreen screen, string? global)
    {
        if (p.Scaling=="player")return "";
        bool native=p.Scaling=="native" || media.Width >= (screen.Mode=="FHD480"?1920:3840);
        if(!native || !(global??"").Contains("CNN",StringComparison.OrdinalIgnoreCase))return "";
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"mpv","shaders");
        string[] names=["KrigBilateral.glsl","SSimDownscaler.glsl"];
        return " --glsl-shaders=\""+string.Join(';',names.Where(n=>File.Exists(Path.Combine(dir,n))).Select(n=>"~~/shaders/"+n))+"\"";
    }
    private static readonly string[] AvProperties=["path","video-params","video-target-params","glsl-shaders","audio-params",
        "audio-out-params","audio-device","sub-delay","sub-speed","current-tracks/sub","frame-drop-count","avsync",
        "display-fps","target-peak","deband","display-names","video-sync","current-ao","vo-passes","video-out-params","vf","pause","time-pos","pid","audio-delay","contrast","saturation","gamma"];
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
            if(pictureOnly && k is not ("target-peak" or "target-prim" or "target-trc" or "target-colorspace-hint" or "inverse-tone-mapping" or "contrast" or "saturation" or "gamma" or "deband"))continue;
            if(k.StartsWith("sub-",StringComparison.Ordinal) && expectedSub!=null && !IsSameTrack(live,expectedSub)){blocked=true;continue;}
            if(k=="vf-add")commands.Add(["vf","add",v]);
            else commands.Add(["set_property_string",k,v]);
        }
        if(commands.Count==0)return blocked?"different-track":"nothing-to-apply";
        var ack=await SendMpvIpcCommandsAsync(commands,1600);
        return !ack.Ok?"player-rejected":blocked?"different-track":"player-accepted";
    }

    private sealed record PlaybackOffsets(string File,int Pid,int Subtitle,int Audio,long Generation);
    private static volatile PlaybackOffsets? _currentOffsets;
    private static long _generation;
    private async Task FollowPlaybackAsync(string path,AvMedia media,AvScreen prior,string? subtitle,bool measure,int delay,int audio,CinemaTiming.Fit? alignment)
    {
        long mine=Interlocked.Increment(ref _generation);
        try
        {
            int misses=0;
            bool first=true, retimed=false;
            string? lastTrack=null;
            string key=AvKey("film",path);
            var priorDevices=Outputs();
            string selected=priorDevices.FirstOrDefault(q=>q.Primary)?.Id??"";
            while(mine==Interlocked.Read(ref _generation))
            {
                await Task.Delay(first?650:misses>0?1100:3200);
                if(mine!=Interlocked.Read(ref _generation))break;
                var read=await QueryMpvIpcPropertiesAsync(["path","current-tracks/sub","pid"],700);
                if(read==null || !read.TryGetValue(1,out var file)||file.ValueKind!=JsonValueKind.String
                    || !string.Equals(file.GetString(),path,StringComparison.OrdinalIgnoreCase))
                {
                    if(++misses>=(first?30:6))break;
                    continue;
                }
                if(mine!=Interlocked.Read(ref _generation))break;
                if(read.TryGetValue(3,out var pid) && pid.ValueKind==JsonValueKind.Number && pid.TryGetInt32(out int process))
                    _currentOffsets=new(path,process,delay,audio,mine);
                misses=0;
                first=false;
                var now=ScreenNow();
                var outputs=Outputs();
                var primary=outputs.FirstOrDefault(q=>q.Primary)?.Id??"";
                var policy=ActiveRules(key,now,outputs);
                if(measure && subtitle!=null && policy.Timing=="auto")
                {
                    measure=false;
                    alignment=await MeasureGermanAsync(path,media);
                    if(mine!=Interlocked.Read(ref _generation))break;
                    policy=ActiveRules(key,now,outputs);
                }
                bool switchOutput=now!=prior || selected!=primary;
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
                if(!policy.Follow && !retimed && subtitle==null && policy.Timing!="manual" && audio==0 && delay==0)break;
                if(policy.Follow && switchOutput)
                {
                    var opts=AvOptions(media,now,policy,null,false,delay,audio);
                    opts.Remove("sub-speed");opts.Remove("sub-delay");
                    if(outputs.Any(o=>o.Id==policy.Route) && WasapiRoute(policy.Route) is {} route)opts["audio-device"]=route;
                    else if(selected!=primary || now.Mode!=prior.Mode)opts["audio-device"]="auto";
                    var status=await UpdateLiveAsync(path,opts,null);
                    _runner.Log("AV",$"{now.Mode} • {now.Hz} Hz • {status}");
                    if(status=="player-accepted"){prior=now;selected=primary;}
                }
            }
        }
        catch(Exception ex){_runner.Log("AV","Playback monitor paused • "+ex.GetType().Name);}
        finally
        {
            var active=_currentOffsets;
            if(active?.Generation==mine) Interlocked.CompareExchange(ref _currentOffsets,null,active);
        }
    }
}
