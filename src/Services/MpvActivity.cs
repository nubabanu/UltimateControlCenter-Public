using System.Text.Json;

namespace UltimateControlCenter.Services;

// Only technical fields, no window titles, filenames, subtitle text or track names.
internal sealed record MpvActivity(int Pid, bool Paused, string VideoOutput, string? AudioOutput, string? Decoder,
    bool? SoftwareRenderer, int? Width, int? Height, string? SourcePrimaries, string? SourceGamma,
    string? TargetPrimaries, string? TargetGamma, double? SourceFps, double? DisplayHz, int? OutputDrops,
    int? DecoderDrops, double? SyncMs, int? ShaderCount, int? SourceChannels, int? OutputChannels,
    int? SourceRate, int? OutputRate, double? SubtitleOffsetMs, string? GraphicsApi, string Session,
    double Position, double? Speed, bool Seeking, long SampleTick);

public sealed partial class CinemaAndSystemService
{
    internal static readonly string[] TechnicalProperties=[
        "pid","pause","current-vo","current-ao","hwdec-current","d3d11-warp","width","height",
        "video-params/primaries","video-params/gamma","video-target-params/primaries","video-target-params/gamma",
        "container-fps","display-fps","frame-drop-count","decoder-frame-drop-count","avsync","glsl-shaders",
        "audio-params/channel-count","audio-out-params/channel-count","audio-params/samplerate",
        "audio-out-params/samplerate","sub-delay","idle-active","time-pos","eof-reached","gpu-api","gpu-context","duration",
        "playlist-current-pos","speed","seeking"];

    internal static async Task<MpvActivity?> ReadPlayerActivityAsync(ProcessTableSnapshot processes)
    {
        var ids=processes.GetPids("mpv");
        if(ids.Count==0)return null;
        long before=Interlocked.Read(ref _generation);
        var reply=await QueryMpvIpcPropertiesAsync(TechnicalProperties,300,eligiblePids:ids);
        if(reply==null || before!=Interlocked.Read(ref _generation))return null;
        return ParsePlayerActivity(reply,ids,before);
    }

    internal static MpvActivity? ParsePlayerActivity(IReadOnlyDictionary<int,JsonElement> data,
        IReadOnlyList<int> eligiblePids,long generation=0)
    {
        JsonElement Get(string key) => data.TryGetValue(Array.IndexOf(TechnicalProperties,key)+1,out var e)?e:default;
        string? Str(string key)
        {
            var e=Get(key);
            if(e.ValueKind!=JsonValueKind.String)return null;
            var text=e.GetString();
            return text is {Length:>0 and <=40} && text.All(c=>char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')?text:null;
        }
        double? Num(string key)
        {
            var e=Get(key);
            return e.ValueKind==JsonValueKind.Number && e.TryGetDouble(out var x) && double.IsFinite(x)?x:null;
        }
        int? Count(string key)
        {
            var e=Get(key);
            return e.ValueKind==JsonValueKind.Number && e.TryGetInt32(out int x) && x>=0?x:null;
        }
        bool? Flag(string key) => Get(key).ValueKind switch
        {
            JsonValueKind.True=>true, JsonValueKind.False=>false,
            _=>Str(key) switch {"yes"=>true,"no"=>false,_=>(bool?)null}
        };
        if(Count("pid") is not int pid || pid<=0 || !eligiblePids.Contains(pid)
            || Str("current-vo") is not string vo || vo=="null" || Flag("pause") is not bool paused
            || Flag("idle-active")==true || Flag("eof-reached")==true || Num("time-pos")==null)return null;
        var shaders=Get("glsl-shaders");
        string? Selected(string key)
        {
            var e=Get(key);
            if(e.ValueKind!=JsonValueKind.Array)return Str(key);
            if(e.GetArrayLength()!=1)return null;
            var option=e[0];
            if(option.ValueKind!=JsonValueKind.Object || !option.TryGetProperty("name",out var name)
                || name.ValueKind!=JsonValueKind.String ||
                option.TryGetProperty("enabled",out var enabled) && enabled.ValueKind==JsonValueKind.False)return null;
            var token=name.GetString();
            return token is "d3d11" or "vulkan" or "opengl" or "winvk" or "angle"?token:null;
        }
        var api=Selected("gpu-api");
        var context=Selected("gpu-context");
        bool d3d=(api=="d3d11" && context is null or "auto" or "d3d11") ||
            (context=="d3d11" && api is null or "auto");
        long started=0;
        try
        {
            using var p=System.Diagnostics.Process.GetProcessById(pid);
            started=p.StartTime.ToUniversalTime().Ticks;
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException
               or System.ComponentModel.Win32Exception or UnauthorizedAccessException or NotSupportedException) { }
        var session=started==0 || Num("duration")==null || Count("playlist-current-pos")==null ? "" :
            Digest(new {pid,started,generation,Duration=Num("duration"),Index=Count("playlist-current-pos")});
        return new(pid,paused,vo,Str("current-ao"),Str("hwdec-current"),d3d?Flag("d3d11-warp"):null,
            Count("width"),Count("height"),Str("video-params/primaries"),Str("video-params/gamma"),
            Str("video-target-params/primaries"),Str("video-target-params/gamma"),Num("container-fps"),
            Num("display-fps"),Count("frame-drop-count"),Count("decoder-frame-drop-count"),Num("avsync")*1000,
            shaders.ValueKind==JsonValueKind.Array?shaders.GetArrayLength():null,
            Count("audio-params/channel-count"),Count("audio-out-params/channel-count"),
            Count("audio-params/samplerate"),Count("audio-out-params/samplerate"),Num("sub-delay")*1000,
            api,session,Num("time-pos")!.Value,Num("speed"),Flag("seeking")!=false,Environment.TickCount64);
    }
}
