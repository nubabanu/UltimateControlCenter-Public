using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace UltimateControlCenter.Services;

public sealed record AvOutput(string Id, string Name, int Channels, int Hz, bool Primary, bool InUse, bool Muted);
public sealed record AvScreen(string Mode, int Hz, int Peak, bool? Hdr,int Width=0,int Height=0,bool Calibrated=true,string Panel="",string Name="",string WindowsId="")
{
    public string ColorStamp {get;init;}="";
    public double RefreshHz {get;init;}
    public double Refresh=>double.IsFinite(RefreshHz) && RefreshHz is >=2 and <=1000 && Math.Abs(RefreshHz-Hz)<1
        ? RefreshHz : Hz is >=2 and <=1000 ? Hz : 0;
    public string Label => $"{(string.IsNullOrWhiteSpace(Name)?(Mode.StartsWith("TV",StringComparison.Ordinal)?"TV":"Display"):Name)} · {Width}×{Height} · {(Hz>1?Hz.ToString(CultureInfo.InvariantCulture):"?")} Hz";
    public string Identity => CinemaAndSystemService.DisplayScope(this);
    public bool Simulated => WindowsId=="preview";
}
public sealed record AvTrack(int Index, string Codec, string Language, int Channels)
{
    public bool Partial {get;init;}
}
public sealed record AvMedia(int Width, int Height, string Transfer, string Primaries, string PixelFormat,
    string Field, bool DolbyVision, string Rate, AvTrack[] Audio, AvTrack[] Subs, string State, string Matrix="unknown",string Range="unknown",double DurationSeconds=0);
public sealed record AvProfile
{
    public string MusicEngine {get;init;}="auto";
    public bool LegacyMusicChain {get;init;}
    public bool LocalMp3Fallback {get;init;}=true;
    public bool PauseOnDisconnect {get;init;}
    public bool DownmixHeadroom {get;init;}=true;
    public string Presentation {get;init;}="auto";
    public string Dynamics {get;init;}="original";
    public string Captions {get;init;}="inherit";
    public bool ConserveBattery {get;init;}=true;
    public string InputMatrix {get;init;}="auto";
    public string InputRange {get;init;}="auto";
    public string InputPrimaries {get;init;}="auto";
    public string InputCurve {get;init;}="auto";
    public string Session {get;init;}="auto";
    public string UnityDisplay {get;init;}="auto";
    public string GameStyle {get;init;}="auto";
    public string Gpu {get;init;}="auto";
    public bool PaceSession {get;init;}
    public string Picture { get; init; } = "auto";
    public string Scaling { get; init; } = "auto";
    public string Banding { get; init; } = "no";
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
    public bool Valid() => Picture is "auto" or "sdr" or "hdr" or "expand" or "player"
        && Presentation is "auto" or "flip" or "legacy" or "software"
        && MusicEngine is "auto" or "direct" or "browser"
        && Dynamics is "original" or "night" or "voice"
        && Captions is "inherit" or "de" or "en" or "tr" or "off"
        && InputMatrix is "auto" or "player" or "bt.601" or "bt.709" or "bt.2020-ncl"
        && InputRange is "auto" or "limited" or "full"
        && InputCurve is "auto" or "player" or "srgb" or "bt.1886" or "pq" or "hlg"
        && InputPrimaries is "auto" or "player" or "bt.601-525" or "bt.601-625" or "bt.709" or "bt.2020"
        && Session is "auto" or "balanced" or "responsive" or "off"
        && Gpu is "auto" or "keep" or "prefer"
        && GameStyle is "auto" or "shooter" or "souls" or "story" or "precision" or "balanced"
        && UnityDisplay is "auto" or "keep" or "desktop" or "1080p" or "borderless"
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
public sealed record AvRules(Dictionary<string, AvPolicyEntry> Profiles, Dictionary<string, AvAlignment> Timing)
{
    public Dictionary<string,AvPolicyEntry> Removed { get; init; } = new();
}
public sealed record AvRequest(string Kind, string Id, string Mode = "", string Device = "", AvProfile? Profile = null,
    string Action = "inspect", string Revision = "", string? Note = null, int Seconds = 4, int Threshold = 35);

public sealed partial class CinemaAndSystemService
{
    private static readonly Lock AvLock = new();
    private static string RulesFile => Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-profiles.json");
    internal static T ReadVerified<T>(string path,Func<T,bool> validate,Func<T> empty,out string status) where T:class
    {
        status="ready";
        if(!File.Exists(path) && !File.Exists(path+".prev"))return empty();
        T? TryRead(string source)
        {
            try
            {
                if(!File.Exists(source))return null;
                using var stream=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                var value=JsonSerializer.Deserialize<T>(stream,UccJson.Web);
                return value!=null && validate(value)?value:null;
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            { return null; }
        }
        var result=TryRead(path);
        if(result!=null)return result;
        var previous=TryRead(path+".prev");
        if(previous==null){status="unavailable";return empty();}
        // Syntax-only recovery accepts a valid JSON document with an invalid schema.
        // The caller holds the per-store lock. Never rotate the rejected data over .prev.
        string temp=path+"."+Guid.NewGuid().ToString("N")+".recover";
        try
        {
            File.Copy(path+".prev",temp);
            if(TryRead(temp)==null){status="backup-read-only";return previous;}
            if(File.Exists(path))
            {
                // A sharing violation must not be interpreted as a corrupt primary.
                using(var check=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
                {
                    if(TryRead(path) is {} current)return current;
                }
                File.Replace(temp,path,path+".corrupt_"+Guid.NewGuid().ToString("N")+".bak");
            }
            else File.Move(temp,path);
            result=TryRead(path);
            if(result!=null){status="recovered";return result;}
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        finally{try{File.Delete(temp);}catch(IOException){}catch(UnauthorizedAccessException){}}
        status="backup-read-only";
        return previous;
    }
    private static string _rulesRecovery="";
    private static bool CanWriteStore(string status)=>status is "ready" or "recovered";
    private static AvRules ReadRules()
    {
        var value=ReadVerified<AvRules>(RulesFile,r=>r.Profiles!=null && r.Timing!=null && r.Removed!=null
            && r.Profiles.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()==r.Profiles.Count
            && r.Removed.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count()==r.Removed.Count
            && r.Profiles.Values.All(x=>x?.Profile?.Valid()==true) && r.Removed.Values.All(x=>x?.Profile?.Valid()==true)
            && r.Timing.Values.All(x=>x?.Fit!=null),()=>new(new(),new()),out var status);
        if(status!="ready" || _rulesRecovery!="recovered")_rulesRecovery=status;
        return value with {Profiles=new(value.Profiles,StringComparer.OrdinalIgnoreCase),
            Removed=new(value.Removed,StringComparer.OrdinalIgnoreCase)};
    }
    private static void SaveRules(AvRules rules)
    {
        if(!CanWriteStore(_rulesRecovery))throw new InvalidDataException("Profile store is read-only.");
        AtomicJsonStore.WriteJson(RulesFile,rules,UccJson.Web);
    }
    internal static string AvKey(string kind,string file)
    {
        string path=kind=="film"?NormalizeCatalogJunctionPath(file):file;
        return kind+"-"+AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))[..24];
    }
    private static string Slot(string key,string mode,string device) => $"{key}|{mode}|{device}";
    public static string ScreenMode(string detected,int hz) =>
        detected.Equals("TV",StringComparison.OrdinalIgnoreCase) ? "TV120" : hz>=360 ? "FHD480" : "4K240";
    internal static string PanelMode(bool tv,int width,int height,int hz)
    {
        if(tv)return hz is >= 118 and <= 121?"TV120":"TV";
        if(width==1920 && height==1080 && hz is >= 470 and <= 490)return "FHD480";
        if(width==3840 && height==2160 && hz is >= 235 and <= 245)return "4K240";
        return "Monitor";
    }
    public static AvScreen ScreenNow() => ResolveScreen(null);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="GetForegroundWindow")]
    private static extern nint ActiveMonitorWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="GetWindowThreadProcessId")]
    private static extern uint ActiveMonitorOwner(nint handle,out int pid);
    internal static AvScreen ProcessScreen(int pid)
    {
        if(pid>0)
        {
            try
            {
                using var process=Process.GetProcessById(pid);
                var hwnd=process.MainWindowHandle;
                var foreground=ActiveMonitorWindow();
                if(foreground!=0)
                {
                    ActiveMonitorOwner(foreground,out var owner);
                    if(owner==pid)hwnd=foreground;
                }
                if(hwnd!=0)return ResolveScreen(System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName);
            }
            catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){ }
        }
        return ScreenNow();
    }
    internal static AvScreen PlaybackScreen(JsonElement names)
    {
        if(names.ValueKind==JsonValueKind.Array && names.GetArrayLength()>0 && names[0].ValueKind==JsonValueKind.String)
            return ResolveScreen(names[0].GetString());
        return ScreenNow();
    }
    private static AvScreen ResolveScreen(string? device)
    {
        var current=string.IsNullOrWhiteSpace(device)?System.Windows.Forms.Screen.PrimaryScreen:
            System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x=>x.DeviceName.Equals(device,StringComparison.OrdinalIgnoreCase));
        if(current==null)return new("Unknown",0,0,null,0,0,false);
        var panel=NativeDisplaySwitchHelper.ReadPanel(current.DeviceName);
        var bounds=current.Bounds;
        int hz=HardwareAndTvService.DisplayHz(current.DeviceName);
        string tvLabel=PcProfileManager.Current.TvDisplayLabel??"";
        bool tv=(!string.IsNullOrEmpty(panel.Name) && (panel.Name.Contains("LG TV",StringComparison.OrdinalIgnoreCase) ||
                 panel.Name.Equals(tvLabel,StringComparison.OrdinalIgnoreCase))) ||
                (current.Primary && NativeDisplaySwitchHelper.GetActiveDisplayInfo().Mode=="TV");
        string mode=PanelMode(tv,bounds.Width,bounds.Height,hz);
        var cfg=new HdrGuardAndModUpdaterService(new ProcessRunner()).LoadNitsConfig();
        int peak=tv?cfg.Tv48PeakNits:mode=="FHD480"?cfg.Desk480PeakNits:cfg.Desk32PeakNits;
        return new(mode,hz,Math.Clamp(peak,80,10000),panel.Hdr,bounds.Width,bounds.Height,false,panel.Id,panel.Name,current.DeviceName){RefreshHz=panel.Rate,ColorStamp=panel.ColorStamp};
    }
    internal static AvScreen[] ConnectedScreens() => System.Windows.Forms.Screen.AllScreens
        .Select(x=>ResolveScreen(x.DeviceName)).Where(x=>x.Panel.Length>0).DistinctBy(x=>x.Identity).ToArray();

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
                    bool active=false,muted=device.AudioEndpointVolume.Mute || device.AudioEndpointVolume.MasterVolumeLevelScalar<=0;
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
                    list.Add(new(device.ID,device.FriendlyName,fmt.Channels,fmt.SampleRate,device.ID.Equals(selected,StringComparison.OrdinalIgnoreCase),active,muted));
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
            string legacy=mode.Split('@')[0];
            string previous=mode.Split('~')[0];
            foreach(var (where,scope) in new[]{ (Slot(key,mode,device),"device"), (Slot(key,mode,""),"display"),
                (Slot(key,previous,device),"shared HDR and SDR device"),(Slot(key,previous,""),"shared HDR and SDR display"),
                (Slot(key,legacy,device),"legacy device"), (Slot(key,legacy,""),"legacy display"),
                (Slot(key,"",""),"title"), (Slot(key.Split('-')[0],"",""),"default")})
                if(entries.TryGetValue(where,out var item) && item.Profile.Valid())return (item.Profile,scope=="device" && device=="" ? (mode=="" ? (key.Contains('-')?"title":"default"):"display"):scope,local);
            if (key.Split('-')[0] is "film" or "tv" &&
                File.Exists(Path.Combine(ProcessRunner.GameToolsDir,"ControlCenter","av-recovery","video-software-default.json")))
                return (new AvProfile {Presentation="software",Picture="sdr",Banding="no"},"graphics incident · CPU fallback",local);
            return (new(),"automatic",local);
        }
    }
    internal static string DisplayScope(AvScreen s)
    {
        string panel=!string.IsNullOrWhiteSpace(s.Panel)?s.Panel:s.Simulated?"preview":
            "unidentified-"+Digest(s.WindowsId)[..12];
        return $"{s.Mode}@{panel}-{s.Width}x{s.Height}-{s.Hz}~{(s.Hdr==true?"HDR":s.Hdr==false?"SDR":"unknown")}";
    }

    public static AvProfile ActiveRules(string key,AvScreen screen,List<AvOutput> devices)
        => ResolveRules(key,DisplayScope(screen),devices.FirstOrDefault(x=>x.Primary)?.Id??"").Policy;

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
        return ResolveRules(AvKey("game",file),DisplayScope(screen),device).Policy;
    }
    internal static string SidecarStamp(string file,string sub)
    {
        var v=new FileInfo(file);
        return $"{v.Length}:{v.LastWriteTimeUtc.Ticks}:"+AtomicJsonStore.ComputeSha256Hex(File.ReadAllBytes(sub));
    }
    public static string? GermanSidecar(string video) => PreferredSidecar(video,"de");
    internal static string? PreferredSidecar(string video,string language)
    {
        if(!SubLangMap.TryGetValue(language,out var info))return null;
        foreach(string tag in new[]{language,info.Iso3,info.Label.ToLowerInvariant(),language switch{"de"=>"deu","fr"=>"fra","nl"=>"nld","zh"=>"zho",_=>language}})
        {
            string sub=Path.ChangeExtension(video,tag+".srt");
            if (new FileInfo(sub) is {Exists:true,Length:>0 and <= 8388608} f && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))return sub;
        }
        return null;
    }
    private string? ProfileSidecar(string video,AvProfile profile)
    {
        var state=LoadCinemaUserState();
        string fallback=profile.Captions!="inherit"?profile.Captions:state.SubtitlesMode=="off"?"off":state.PreferredSubLang;
        return PreferredSidecar(video,ResolveEffectiveLang(null,state.SubLangOverrides,FilmPathId(video),fallback,true));
    }

    private static CinemaTiming.Fit? KnownTiming(string key,string file,string? sub)
    {
        if(sub==null)return null;
        string stamp=SidecarStamp(file,sub);
        lock(AvLock)return ReadRules().Timing.TryGetValue(key,out var record)&&record.Stamp==stamp && record.Fit.Algorithm==CinemaTiming.CurrentAlgorithm && record.Fit.Reason!="insufficient-reference"?record.Fit:null;
    }
    internal static bool PartialTrackTitle(string? title) => !string.IsNullOrWhiteSpace(title) &&
        new[]{"forced","signs only","songs only","erzwungen","nur fremd","commentary","kommentar","zorunlu"}
            .Any(token=>title.Contains(token,StringComparison.OrdinalIgnoreCase));
    internal static string SidecarLanguage(string video,string sub) =>
        ExtractLangBadgeFromTokens(Path.GetFileNameWithoutExtension(sub)[Path.GetFileNameWithoutExtension(video).Length..],"und").ToLowerInvariant();
    internal static AvTrack? TimingReference(IEnumerable<AvTrack> tracks,string language="de")=>tracks.Where(t=>!t.Partial)
        .OrderBy(t=>LanguageMatches(t.Language,language)?0:LanguageMatches(t.Language,"en")?1:2)
        .ThenBy(t=>t.Index).FirstOrDefault();

    public async Task<CinemaTiming.Fit?> MeasureSidecarAsync(string file,AvMedia media,string? sidecar,string? selectedKey=null)
    {
        if(sidecar==null || media.Subs.Length==0)return null;
        string stamp=SidecarStamp(file,sidecar);
        var cues=Wave4SemanticMediaAndHardwareService.ParseSrtCues(await File.ReadAllTextAsync(sidecar));
        var track=TimingReference(media.Subs,SidecarLanguage(file,sidecar));
        if(track==null)return null;
        var reference=await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(_runner,file,track.Index,track.Codec=="hdmv_pgs_subtitle");
        if(reference.Count==0)return null;
        var fit=CinemaTiming.MeasureWithCoverage(cues.Select(x=>x.StartMs),reference,media.DurationSeconds);
        if(fit.Reason=="insufficient-reference")return fit;
        if(stamp!=SidecarStamp(file,sidecar))return null;
        lock(AvLock)
        {
            var rules=ReadRules();
            if(!CanWriteStore(_rulesRecovery))return fit;
            rules.Timing[selectedKey??AvKey("film",file)]=new(stamp,fit);
            SaveRules(rules);
        }
        return fit;
    }
    private static readonly Dictionary<string,(long Length,long Stamp,AvMedia Media)> Metadata=new(StringComparer.OrdinalIgnoreCase);
    internal sealed record MediaSourceCheck(string State,int Checked,int Empty,long Length);
    internal static MediaSourceCheck InspectMediaSource(string file,bool deep,CancellationToken cancel)
    {
        if(!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal)
            || UniversalPlatformResolver.ShouldSkipSleepingStorage(file))return new("skipped",0,0,0);
        try
        {
            var info=new FileInfo(file);
            if(!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))return new("unavailable",0,0,0);
            long length=info.Length;
            if(length<4096)return new("small file",0,0,length);
            int size=(int)Math.Min(8192,length);
            using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,4096,FileOptions.RandomAccess);
            Span<byte> region=stackalloc byte[size];
            int count=0,zeros=0;
            bool header=false;
            string? indexWarning=null;
            bool wave=false;
            long previous=-1;
            foreach(int portion in deep?new[]{0,125,250,375,500,625,750,875,950,980,990,995,1000}:new[]{0})
            {
                cancel.ThrowIfCancellationRequested();
                long offset=(long)((length-size)*(portion/1000d));
                if(previous>=0 && offset-previous<size)continue;
                stream.Position=previous=offset;
                if(stream.ReadAtLeast(region,size,false)!=size)return new("file changed",count,zeros,length);
                count++;
                if(portion==0)
                {
                    indexWarning=MediaIndex.Check(stream,region,cancel);
                    wave=region.StartsWith("RIFF"u8) && region[8..].StartsWith("WAVE"u8);
                }
                if(!region.ContainsAnyExcept((byte)0))
                {
                    zeros++;
                    if(portion==0)header=true;
                }
            }
            if(stream.Length!=length || File.GetLastWriteTimeUtc(file)!=info.LastWriteTimeUtc)return new("file changed",count,zeros,length);
            // Silence is valid PCM. A zero payload by itself is not evidence of missing WAV data.
            return new(indexWarning??(header?"empty header":zeros>0&&!wave?"empty regions":"sampled"),count,zeros,length);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException)
        {return new("unavailable",0,0,0);}
    }

    public static bool EmptyMatroskaHeader(string file) =>
        string.Equals(Path.GetExtension(file),".mkv",StringComparison.OrdinalIgnoreCase) && EmptyMediaHeader(file);
    internal static bool EmptyMediaHeader(string file)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is not (".mkv" or ".mp4" or ".flac" or ".m4a" or ".avi" or ".mov" or ".wav" or ".webm" or ".ogg" or ".opus"))return false;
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
            if(EmptyMediaHeader(file))return Error(Path.GetExtension(file).Equals(".mkv",StringComparison.OrdinalIgnoreCase)?"empty-mkv-header":"empty-media-header");
            var args=new List<string>{"-v","error","-protocol_whitelist","file","-threads","2"};
            if(sample)args.AddRange(["-read_intervals","%+#240","-show_frames"]);
            args.AddRange(["-show_entries","stream=index,codec_type,codec_name,width,height,avg_frame_rate,color_range,color_space,color_transfer,color_primaries,pix_fmt,field_order,channels:stream_disposition=attached_pic,forced,comment:stream_tags=language,title:stream_side_data=side_data_type:format=duration"+(sample?":frame=media_type,stream_index":""),"-of","json",file]);
            var p=await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,args,sample?22000:6500,logActivity:false);
            if(!p.Ok)return Error(sample && p.ExitCode==-1 ? "sample-timeout" : "probe-failed");
            var data=JsonNode.Parse(p.StdOut);
            var streams=data?["streams"]?.AsArray().OfType<JsonObject>().ToList()??[];
            var v=streams.FirstOrDefault(s=>s["codec_type"]?.ToString()=="video" && s["disposition"]?["attached_pic"]?.ToString()!="1");
            if(v==null || v["width"]==null)return Error("no-video");
            AvTrack[] Tracks(string type)=>streams.Where(s=>s["codec_type"]?.ToString()==type).Select(s=>new AvTrack(
                s["index"]!.GetValue<int>(),s["codec_name"]?.ToString()??"",s["tags"]?["language"]?.ToString()??"",s["channels"]?.GetValue<int>()??0)
                {
                    Partial=s["disposition"]?["forced"]?.ToString()=="1" || s["disposition"]?["comment"]?.ToString()=="1" ||
                        PartialTrackTitle(s["tags"]?["title"]?.ToString())
                }).ToArray();
            string state=sample?VideoSampleState(file,length,stamp,data?["frames"] as JsonArray,
                v["index"]?.GetValue<int>(),p.StdErr):"metadata";
            double.TryParse(data?["format"]?["duration"]?.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,out double duration);
            var media=new AvMedia(v["width"]!.GetValue<int>(),v["height"]!.GetValue<int>(),v["color_transfer"]?.ToString()??"unknown",
                v["color_primaries"]?.ToString()??"unknown",v["pix_fmt"]?.ToString()??"",v["field_order"]?.ToString()??"",
                v["side_data_list"]?.ToString().Contains("DOVI",StringComparison.OrdinalIgnoreCase)==true,
                v["avg_frame_rate"]?.ToString()??"",Tracks("audio"),Tracks("subtitle"),state,v["color_space"]?.ToString()??"unknown",v["color_range"]?.ToString()??"unknown",double.IsFinite(duration)?duration:0);
            if(media.Width>0 && (!sample || state=="sample-decoded"))lock(AvLock)
            {
                if(Metadata.Count>=512)Metadata.Clear();
                Metadata[file]=(length,stamp,media with {State="metadata"});
            }
            return media;
        }
        catch(Exception){return Error("probe-failed");}
    }
}
