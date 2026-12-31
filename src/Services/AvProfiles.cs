using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed record AvOutput(string Id, string Name, int Channels, int Hz, bool Primary, bool InUse, bool Muted);
public sealed record AvScreen(string Mode, int Hz, int Peak, bool? Hdr,int Width=0,int Height=0);
public sealed record AvTrack(int Index, string Codec, string Language, int Channels);
public sealed record AvMedia(int Width, int Height, string Transfer, string Primaries, string PixelFormat,
    string Field, bool DolbyVision, string Rate, AvTrack[] Audio, AvTrack[] Subs, string State, string Matrix="unknown",string Range="unknown");
public sealed record AvProfile
{
    public string InputMatrix {get;init;}="auto";
    public string InputRange {get;init;}="auto";
    public string InputPrimaries {get;init;}="auto";
    public string InputCurve {get;init;}="auto";
    public string Session {get;init;}="auto";
    public string UnityDisplay {get;init;}="keep";
    public string Gpu {get;init;}="auto";
    public bool PaceSession {get;init;}
    public string Picture { get; init; } = "auto";
    public string Scaling { get; init; } = "auto";
    public string Banding { get; init; } = "auto";
    public int Peak { get; init; }
    public int Gamma { get; init; }
    public int Saturation { get; init; }
    public int Contrast { get; init; }
    public bool Follow { get; init; } = true;
    public string Layout { get; init; } = "auto-safe";
    public int AudioMs { get; init; }
    public string Route { get; init; } = "";
    public string Timing { get; init; } = "auto";
    public int DelayMs { get; init; }
    public double Speed { get; init; } = 1;
    public string Quality { get; init; } = "optimal";
    public bool ZeroBlur { get; init; }
    public bool Graphics { get; init; } = true;
    public bool SyncHdr { get; init; } = true;
    public bool Performance { get; init; }
    public bool SkipIntros { get; init; }
    public string Upscale {get;init;}="inherit";
    public int TargetFps { get; init; }
    public bool Valid() => Picture is "auto" or "sdr" or "hdr" or "player"
        && InputMatrix is "auto" or "player" or "bt.601" or "bt.709" or "bt.2020-ncl"
        && InputRange is "auto" or "limited" or "full"
        && InputCurve is "auto" or "player" or "srgb" or "bt.1886" or "pq" or "hlg"
        && InputPrimaries is "auto" or "player" or "bt.601-525" or "bt.601-625" or "bt.709" or "bt.2020"
        && Session is "auto" or "balanced" or "responsive" or "off"
        && Gpu is "auto" or "keep" or "prefer"
        && UnityDisplay is "keep" or "desktop" or "1080p" or "borderless"
        && Scaling is "auto" or "native" or "player"
        && Banding is "auto" or "yes" or "no" or "player"
        && Layout is "auto-safe" or "stereo" or "auto" or "5.1" or "7.1"
        && Timing is "auto" or "manual" or "off" && Speed is >= .9 and <= 1.1
        && DelayMs is >= -120000 and <= 120000 && AudioMs is >= -5000 and <= 5000
        && Peak is 0 or >= 80 and <= 10000 && Gamma is >= -30 and <= 30
        && Saturation is >= -50 and <= 50 && Contrast is >= -50 and <= 50
        && Route != null && Route.Length <= 200
        && Upscale is "inherit" or "native" or "quality" or "balanced" or "performance"
        && Quality is "optimal" or "quality" or "balanced" or "high_fps" && TargetFps is >= 0 and <= 1000;
}

public sealed record AvPolicyEntry(AvProfile Profile, AvProfile? Previous, DateTime Changed);
public sealed record AvAlignment(string Stamp, CinemaTiming.Fit Fit);
public sealed record AvRules(Dictionary<string, AvPolicyEntry> Profiles, Dictionary<string, AvAlignment> Timing);
public sealed record AvRequest(string Kind, string Id, string Mode = "", string Device = "", AvProfile? Profile = null,
    string Action = "inspect", string Revision = "", string? Note = null, int Seconds = 4, int Threshold = 35);

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock AvLock = new();
    private static string RulesFile => Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-profiles.json");
    private static AvRules ReadRules()
    {
        if(!File.Exists(RulesFile)) return new(new(), new());
        var rules=JsonSerializer.Deserialize<AvRules>(File.ReadAllText(RulesFile), UccJson.Web);
        if (rules?.Profiles == null || rules.Timing == null) throw new InvalidDataException("Unreadable AV profile store");
        return rules;
    }
    private static void SaveRules(AvRules rules) => AtomicJsonStore.WriteJson(RulesFile,rules,UccJson.Web);
    internal static string AvKey(string kind,string file)
    {
        string path=kind=="film"?NormalizeCatalogJunctionPath(file):file;
        return kind+"-"+AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))[..24];
    }
    private static string Slot(string key,string mode,string device) => $"{key}|{mode}|{device}";
    public static string ScreenMode(string detected,int hz) =>
        detected.Equals("TV",StringComparison.OrdinalIgnoreCase) ? "TV120" : hz>=360 ? "FHD480" : "4K240";
    public static AvScreen ScreenNow()
    {
        int hz=NativeDisplaySwitchHelper.GetPrimaryRefreshRateHz();
        string mode=ScreenMode(NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode,hz);
        var cfg=new HdrGuardAndModUpdaterService(new ProcessRunner()).LoadNitsConfig();
        int peak=mode=="TV120"?cfg.Tv48PeakNits:mode=="FHD480"?cfg.Desk480PeakNits:cfg.Desk32PeakNits;
        var state=NativeDisplaySwitchHelper.ControlWindowsHdrNative("Query");
        var bounds=System.Windows.Forms.Screen.PrimaryScreen?.Bounds;
        return new(mode,hz,Math.Clamp(peak,80,10000),state.Ok && (state.EnabledCount==0 || state.EnabledCount==state.Displays.Count) ? state.EnabledCount>0 : null,bounds?.Width??0,bounds?.Height??0);
    }
    public static List<AvOutput> Outputs(ISet<int>? processes=null)
    {
        var list=new List<AvOutput>();
        try
        {
            using var en=new MMDeviceEnumerator();
            string selected="";
            try { using var def=en.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia); selected=def.ID; }catch{}
            foreach(var device in en.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
            {
                using(device)
                try
                {
                    using var client=device.CreateAudioClient();
                    var fmt=client.MixFormat;
                    bool active=false,muted=device.AudioEndpointVolume.Mute;
                    if(processes!=null)
                    {
                        var sessions=device.AudioSessionManager.Sessions;
                        for(int i=0;i<sessions.Count;i++)
                        {
                            using var s=sessions[i];
                            if(!processes.Contains((int)s.GetProcessID) || (int)s.State!=1) continue;
                            active=true;
                            muted |= s.SimpleAudioVolume.Mute || s.SimpleAudioVolume.Volume==0;
                        }
                    }
                    list.Add(new(device.ID,device.FriendlyName,fmt.Channels,fmt.SampleRate,device.ID==selected,active,muted));
                }
                catch(Exception){ /* Endpoint can disappear during hot-plug. */ }
            }
        }
        catch(Exception){ /* Audio service offline. */ }
        return list;
    }
    private static (AvProfile Policy,string Source,AvPolicyEntry? Local) ResolveRules(string key,string mode,string device)
    {
        lock(AvLock)
        {
            var entries=ReadRules().Profiles;
            entries.TryGetValue(Slot(key,mode,device),out var local);
            foreach(var (where,scope) in new[]{ (Slot(key,mode,device),"device"), (Slot(key,mode,""),"display"),
                (Slot(key,"",""),"title"), (Slot(key.Split('-')[0],"",""),"default")})
                if(entries.TryGetValue(where,out var item) && item.Profile.Valid())return (item.Profile,scope=="device" && device=="" ? (mode=="" ? (key.Contains('-')?"title":"default"):"display"):scope,local);
            return (new(),"automatic",local);
        }
    }
    public static AvProfile ActiveRules(string key,AvScreen screen,List<AvOutput> devices)
        => ResolveRules(key,screen.Mode,devices.FirstOrDefault(x=>x.Primary)?.Id??"").Policy;

    internal static AvProfile ActiveGameRules(string file,AvScreen screen)
    {
        string device="";
        try
        {
            using var en=new MMDeviceEnumerator();
            using var def=en.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            device=def.ID;
        }
        catch{ /* Display or title rule when no render device is connected. */ }
        return ResolveRules(AvKey("game",file),screen.Mode,device).Policy;
    }
    internal static string SidecarStamp(string file,string sub)
    {
        var v=new FileInfo(file);
        return $"{v.Length}:{v.LastWriteTimeUtc.Ticks}:"+AtomicJsonStore.ComputeSha256Hex(File.ReadAllBytes(sub));
    }
    public static string? GermanSidecar(string video)
    {
        foreach(string tag in new[]{"de","deu","ger","german"})
        {
            string sub=Path.ChangeExtension(video,tag+".srt");
            if (new FileInfo(sub) is {Exists:true,Length:>0 and <= 8388608})return sub;
        }
        return null;
    }
    private static CinemaTiming.Fit? KnownTiming(string key,string file,string? sub)
    {
        if(sub==null)return null;
        string stamp=SidecarStamp(file,sub);
        lock(AvLock)return ReadRules().Timing.TryGetValue(key,out var record)&&record.Stamp==stamp && record.Fit.Reason!="insufficient-reference"?record.Fit:null;
    }
    public async Task<CinemaTiming.Fit?> MeasureGermanAsync(string file,AvMedia media)
    {
        var sidecar=GermanSidecar(file);
        if(sidecar==null || media.Subs.Length==0)return null;
        string stamp=SidecarStamp(file,sidecar);
        var cues=Wave4SemanticMediaAndHardwareService.ParseSrtCues(await File.ReadAllTextAsync(sidecar));
        var track=media.Subs.OrderBy(t=>t.Language is "de" or "ger" or "deu"?0:t.Language=="eng"?1:2).First();
        var reference=await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(_runner,file,track.Index,track.Codec=="hdmv_pgs_subtitle");
        if(reference.Count==0)return null;
        var fit=CinemaTiming.Measure(cues.Select(x=>x.StartMs),reference);
        if(fit.Reason=="insufficient-reference")return fit;
        if(stamp!=SidecarStamp(file,sidecar))return null;
        lock(AvLock)
        {
            var rules=ReadRules();
            rules.Timing[AvKey("film",file)]=new(stamp,fit);
            SaveRules(rules);
        }
        return fit;
    }
    private static readonly Dictionary<string,(long Length,long Stamp,AvMedia Media)> Metadata=new(StringComparer.OrdinalIgnoreCase);
    public static bool EmptyMatroskaHeader(string file)
    {
        if(!string.Equals(Path.GetExtension(file),".mkv",StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            using var stream=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            Span<byte> header=stackalloc byte[4096];
            return stream.ReadAtLeast(header,header.Length,false)==header.Length && !header.ContainsAnyExcept((byte)0);
        }
        catch(IOException){return false;}
        catch(UnauthorizedAccessException){return false;}
    }
    public async Task<AvMedia> ProbeAvAsync(string file,bool sample=false)
    {
        static AvMedia Error(string state)=>new(0,0,"","","","",false,"",[],[],state);
        if(UniversalPlatformResolver.ShouldSkipSleepingStorage(file))return Error("sleeping");
        if(!File.Exists(file) || !File.Exists(ProcessRunner.FfprobeExe))return Error("unavailable");
        try
        {
            var fileInfo=new FileInfo(file);
            long length=fileInfo.Length,stamp=fileInfo.LastWriteTimeUtc.Ticks;
            if(!sample)
                lock(AvLock)if(Metadata.TryGetValue(file,out var cached) && cached.Length==length && cached.Stamp==stamp)return cached.Media;
            if(EmptyMatroskaHeader(file))return Error("empty-mkv-header");
            var args=new List<string>{"-v","error","-protocol_whitelist","file","-threads","2"};
            if(sample)args.AddRange(["-read_intervals","%+#240","-show_frames"]);
            args.AddRange(["-show_entries","stream=index,codec_type,codec_name,width,height,avg_frame_rate,color_range,color_space,color_transfer,color_primaries,pix_fmt,field_order,channels:stream_disposition=attached_pic:stream_tags=language:stream_side_data=side_data_type"+(sample?":frame=media_type":""),"-of","json",file]);
            var p=await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,args,sample?22000:6500,logActivity:false);
            if(!p.Ok)return Error("probe-failed");
            var data=JsonNode.Parse(p.StdOut);
            var streams=data?["streams"]?.AsArray().OfType<JsonObject>().ToList()??[];
            var v=streams.FirstOrDefault(s=>s["codec_type"]?.ToString()=="video" && s["disposition"]?["attached_pic"]?.ToString()!="1");
            if(v==null || v["width"]==null)return Error("no-video");
            AvTrack[] Tracks(string type)=>streams.Where(s=>s["codec_type"]?.ToString()==type).Select(s=>new AvTrack(
                s["index"]!.GetValue<int>(),s["codec_name"]?.ToString()??"",s["tags"]?["language"]?.ToString()??"",s["channels"]?.GetValue<int>()??0)).ToArray();
            bool decoded=data?["frames"]?.AsArray().Any(x=>x?["media_type"]?.ToString()=="video")==true;
            var media=new AvMedia(v["width"]!.GetValue<int>(),v["height"]!.GetValue<int>(),v["color_transfer"]?.ToString()??"unknown",
                v["color_primaries"]?.ToString()??"unknown",v["pix_fmt"]?.ToString()??"",v["field_order"]?.ToString()??"",
                v["side_data_list"]?.ToString().Contains("DOVI",StringComparison.OrdinalIgnoreCase)==true,
                v["avg_frame_rate"]?.ToString()??"",Tracks("audio"),Tracks("subtitle"),sample ? decoded?"sample-decoded":"no-frames" : "metadata",v["color_space"]?.ToString()??"unknown",v["color_range"]?.ToString()??"unknown");
            if(media.Width>0 && (!sample || decoded))lock(AvLock)
            {
                if(Metadata.Count>=512)Metadata.Clear();
                Metadata[file]=(length,stamp,media with {State="metadata"});
            }
            return media;
        }
        catch(Exception){return Error("probe-failed");}
    }
}
