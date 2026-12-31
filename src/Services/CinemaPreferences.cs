using Microsoft.Win32;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed record CinemaDevices(string Headphones="",string SecondHeadphones="",string Speakers="",string Tv="");
public sealed record CinemaSave(bool Ok, string Message);

public sealed partial class CinemaAndSystemService
{
    private readonly Lock _cinemaSettingsLock = new();
    private const string MpcSettings = @"Software\MPC-HC\MPC-HC\Settings";
    internal const string DefaultMpcSubtitleStyle="20;20;20;20;2;0;2.000000;2.000000;3.000000;3.000000;0xc8c8c8;0x00ffff;0x000000;0x000000;0x00;0x00;0x00;0x80;1;Calibri;18.000000;100.000000;100.000000;0.000000;700;0;0;0;0;0.000000;0.000000;0.000000;0.000000;2";
    private const string MpcRenderer = @"Software\MPC-BE Filters\MPC Video Renderer";
    private const string MpcAudio = @"Software\MPC-HC\MPC-HC\Internal Filters\LAVAudio";
    internal sealed record CinemaValue(string Path,string Key,object Value);

    // Build the complete set of proposed writes before touching either player.
    // mpv gets its options on the command line. Standalone players keep their settings.
    internal static List<CinemaValue> PrepareCinemaChanges(JsonElement p, CinemaUserState st, Func<string?> readStyle, out bool stateChanged)
    {
        bool change=false;
        var list=new List<CinemaValue>();
        void Add(string group,string name,object value) => list.Add(new(group,name,value));
        bool Has(string key) => p.TryGetProperty(key,out _);
        string Text(string key) => p.GetProperty(key).GetString()?.Trim() ?? "";
        bool Flag(string key) => p.GetProperty(key).GetBoolean();
        int Number(string key,int min,int max)
        {
            if(!p.GetProperty(key).TryGetInt32(out int n) || n<min || n>max)
                throw new InvalidDataException($"{key} must be between {min} and {max}.");
            return n;
        }
        string Pick(string key, params string[] choices) =>
            choices.Contains(Text(key),StringComparer.Ordinal) ? Text(key) : throw new InvalidDataException($"Invalid {key}.");
        string Lang(string key) => SubLangMap.ContainsKey(Text(key)) ? Text(key).ToLowerInvariant() :
            throw new InvalidDataException($"Choose a supported language for {key}.");
        foreach (var field in p.EnumerateObject())
        {
            switch(field.Name)
            {
                case "preferredAudioLang": st.PreferredAudioLang=Lang(field.Name);break;
                case "secondaryAudioLang": st.SecondaryAudioLang=Lang(field.Name);break;
                case "preferredSubLang": st.PreferredSubLang=Lang(field.Name);break;
                case "secondarySubLang": st.SecondarySubLang=Lang(field.Name);break;
                case "subtitlesMode": st.SubtitlesMode=Pick(field.Name,"auto","off");break;
                case "dualSubMode":
                    st.DualSubMode=Text(field.Name)=="off"?"off":Lang(field.Name);
                    st.DualSubExplicit=true;
                    break;
                case "autoFetchSubOnPlay":st.AutoFetchSubOnPlay=Flag(field.Name);break;
                case "translateMissingSubtitles":st.TranslateMissingSubtitles=Flag(field.Name);break;
                case "cinemaPlayer":st.CinemaPlayer=Pick(field.Name,"mpv","mpchc");break;
                case "mpvUpscaler":st.MpvUpscaler=Pick(field.Name,"ArtCNN_C4F32","FSRCNNX_x2_16-0-4-1","EWA_Lanczos");break;
                case "outputRoles":
                    var roles=st.OutputRoles??new CinemaDevices();
                    var seen=new HashSet<string>();
                    foreach(var item in field.Value.EnumerateObject())
                    {
                        if(!seen.Add(item.Name))throw new InvalidDataException("Repeated output role.");
                        string? id=item.Value.GetString();
                        if(id==null || id!="" && (!id.StartsWith("{0.0.0.00000000}.{",StringComparison.Ordinal)
                            || id.Length!="{0.0.0.00000000}.".Length+38 || WasapiRoute(id)==null))
                            throw new InvalidDataException("Choose a Windows playback endpoint or Auto.");
                        roles=item.Name switch
                        {
                            "headphones"=>roles with {Headphones=id},
                            "secondHeadphones"=>roles with {SecondHeadphones=id},
                            "speakers"=>roles with {Speakers=id},
                            "tv"=>roles with {Tv=id},
                            _=>throw new InvalidDataException("Unknown output role.")
                        };
                    }
                    if(seen.Count==0) throw new InvalidDataException("No output roles were supplied.");
                    if(roles.Headphones!="" && roles.Headphones.Equals(roles.SecondHeadphones,StringComparison.OrdinalIgnoreCase) ||
                       roles.Speakers!="" && roles.Speakers.Equals(roles.Tv,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("For two outputs, choose distinct Windows playback endpoints.");
                    st.OutputRoles=roles;break;
                case "mpvInverseToneMapping":throw new InvalidDataException("Set SDR → HDR in Picture & sound on the target display.");
                default:continue;
            }
            change=true;
        }
        if(Has("visualProfile"))
        {
            bool grain=Pick("visualProfile","Reference35mm","Restoration4K")=="Reference35mm";
            Add(MpcRenderer,"VPScaling",grain?0:1);
            Add(MpcRenderer,"VPSuperResolution",grain?0:2);
            Add(MpcRenderer,"Upscaling",5);
            Add(MpcRenderer,"Dither",1);
            Add(MpcSettings,"Shaders11PreScale",grain?"":"Debanding.hlsl|");
            Add(MpcSettings,"Shaders11PostScale",grain?"":"Adaptive sharpen.hlsl|");
            Add(MpcSettings,"ToggleShader",grain?0:1);
            Add(MpcSettings,"ToggleShader11",grain?0:1);
        }
        if(Has("textureFormat"))
        {
            int n=Number("textureFormat",10,16);
            if(n!=10 && n!=16)throw new InvalidDataException("Choose 10-bit or 16-bit textures.");
            Add(MpcRenderer,"TextureFormat",n);
        }
        if(Has("hdrDisplayNits"))Add(MpcRenderer,"HdrDisplayNits",Number("hdrDisplayNits",400,4000));
        if(Has("hdrOsdBrightness"))Add(MpcRenderer,"HdrOsdBrightness",Number("hdrOsdBrightness",0,2));
        if(Has("hdrPassthrough"))Add(MpcRenderer,"HdrPassthrough",Flag("hdrPassthrough")?1:0);
        if(Has("hdrPreferDoVi"))Add(MpcRenderer,"HdrPreferDoVi",Flag("hdrPreferDoVi")?1:0);
        if(Has("showStatisticsOverlay"))Add(MpcRenderer,"ShowStatistics",Flag("showStatisticsOverlay")?1:0);
        if(Has("colorHex") || Has("fontFamily") || Has("fontSize") || Has("bold"))
        {
            string style=readStyle() ?? DefaultMpcSubtitleStyle;
            var parts=style.Split(';');
            if(parts.Length<34 || string.IsNullOrWhiteSpace(parts[19]) ||
                parts.Take(34).Select((entry,i)=>i switch {
                    19=>true, >=10 and <=17=>Regex.IsMatch(entry.Trim(),@"\A0[xX][0-9A-Fa-f]{1,8}\z"),
                    33=>int.TryParse(entry,NumberStyles.Integer,CultureInfo.InvariantCulture,out _),
                    _=>double.TryParse(entry,NumberStyles.Float,CultureInfo.InvariantCulture,out double d) && double.IsFinite(d)
                }).Contains(false))
                throw new InvalidDataException("MPC-HC subtitle format is unrecognized. Its original style was preserved.");
            if(Has("colorHex"))
            {
                string hex=Text("colorHex");
                if(hex.StartsWith('#'))hex=hex[1..];
                if(!Regex.IsMatch(hex,@"\A[0-9a-fA-F]{6}\z"))throw new InvalidDataException("Choose an RGB color.");
                parts[10]="0x"+(hex[4..]+hex[2..4]+hex[..2]).ToLowerInvariant();
            }
            if(Has("fontFamily"))
            {
                string family=Text("fontFamily");
                if(family.Length is 0 or >128 || family.Contains(';') || family.Any(char.IsControl))
                    throw new InvalidDataException("Choose a valid font.");
                parts[19]=family;
            }
            if(Has("fontSize"))parts[20]=Number("fontSize",10,42).ToString("F6",CultureInfo.InvariantCulture);
            if(Has("bold"))parts[24]=Flag("bold")?"700":"400";
            Add(MpcSettings,"SPDefaultStyle",string.Join(';',parts));
        }
        if(Has("verticalPosPct")) Add(MpcSettings,"SPVerPos",Number("verticalPosPct",60,98));
        if(Has("overrideAllStyles"))
        {
            Add(MpcSettings,"OverrideDefaultStyle",1);
            Add(MpcSettings,"OverrideAllStyles",Flag("overrideAllStyles")?1:0);
        }
        if(Has("autoDownload"))
        {
            Add(MpcSettings,"AutoDownloadSubtitles",Flag("autoDownload")?1:0);
            Add(MpcSettings,"AutoSaveDownloadedSubtitles",Flag("autoDownload")?1:0);
        }
        if(Has("launchFullScreen"))Add(MpcSettings,"LaunchFullScreen",Flag("launchFullScreen")?1:0);
        if(Has("showSeekOsd")) Add(MpcSettings,"ShowOSD",Flag("showSeekOsd")?1:0);
        if(Has("audioSyncDelayMs"))
        {
            int ms=Number("audioSyncDelayMs",-5000,5000);
            Add(MpcSettings,"EnableAudioTimeShift",ms==0?0:1);
            Add(MpcSettings,"AudioTimeShift",ms);
        }
        if(Has("audioTarget"))
        {
            int bit=Pick("audioTarget","TV","Desk")=="TV"?1:0;
            foreach(string codec in new[]{"ac3","eac3","truehd","dts"})Add(MpcAudio,"Bitstreaming_"+codec,bit);
        }
        if(Has("copyLanguagesToMpc") && Flag("copyLanguagesToMpc"))
        {
            Add(MpcSettings,"AudioLanguageOrder",BuildMpcLangOrder(st.PreferredAudioLang,st.SecondaryAudioLang));
            Add(MpcSettings,"SubtitlesLanguageOrder",st.SubtitlesMode=="off"?"":BuildMpcLangOrder(st.PreferredSubLang,st.SecondarySubLang));
        }
        stateChanged=change;
        return list;
    }

    public Task<CinemaSave> SaveCinemaEngineSettingsAsync(JsonElement p, bool persistDisplayPeakNits=true)
    {
        // The legacy parameter remains for older recipe calls. Calibrating Windows
        // or a display is a separate action from setting an MPC renderer target.
        lock(_cinemaSettingsLock) return Task.FromResult(ApplyCinemaPreferences(p));
    }

    private CinemaSave ApplyCinemaPreferences(JsonElement p)
    {
        var rollback=new Stack<Action>();
        try
        {
            string? Style()
            {
                using var settings=Registry.CurrentUser.OpenSubKey(MpcSettings);
                return settings?.GetValue("SPDefaultStyle") as string;
            }
            string? original=AtomicJsonStore.ReadTextOrRecoverPrev(_cinemaUserStatePath);
            var st=original==null && !File.Exists(_cinemaUserStatePath)?new CinemaUserState():
                JsonSerializer.Deserialize<CinemaUserState>(original??"") ?? throw new InvalidDataException("Unreadable cinema settings. Restore your snapshot.");
            var writes=PrepareCinemaChanges(p,st,Style,out bool updateLibrary);
            if(writes.Count==0 && !updateLibrary) return new(false,"No supported settings were supplied.");
            if(writes.Count>0 && PcProfileManager.LocalOnly)return new(false,"MPC-HC settings require a normal, non-isolated session.");
            foreach(var value in writes)
            {
                using var key=Registry.CurrentUser.CreateSubKey(value.Path);
                object? prior=key.GetValue(value.Key,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if(Equals(prior,value.Value))continue;
                var kind=prior==null?RegistryValueKind.Unknown:key.GetValueKind(value.Key);
                var target=value.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String;
                key.SetValue(value.Key,value.Value,target);
                rollback.Push(()=>
                {
                    using var k=Registry.CurrentUser.OpenSubKey(value.Path,true) ?? throw new IOException("Missing MPC key.");
                    if(!Equals(k.GetValue(value.Key),value.Value))throw new IOException("MPC-HC changed a setting during recovery.");
                    if(prior==null)k.DeleteValue(value.Key);else k.SetValue(value.Key,prior,kind);
                });
                if(!Equals(key.GetValue(value.Key),value.Value))throw new IOException($"MPC-HC did not retain {value.Key}.");
            }
            if(p.TryGetProperty("visualProfile",out var preset))
            {
                string file=Path.Combine(ProcessRunner.GameToolsDir,"cinema-visual-mode.txt");
                byte[]? before=File.Exists(file)?File.ReadAllBytes(file):null;
                string name=preset.GetString()!;
                File.WriteAllText(file,name,Encoding.ASCII);
                rollback.Push(()=>
                {
                    if(File.ReadAllText(file)!=name)throw new IOException("Profile changed during save.");
                    if(before==null)File.Delete(file);else File.WriteAllBytes(file,before);
                });
            }
            if(updateLibrary)
            {
                if(AtomicJsonStore.ReadTextOrRecoverPrev(_cinemaUserStatePath)!=original)
                    throw new IOException("Movie history changed during review. Retry with current settings.");
                AtomicJsonStore.WriteJson(_cinemaUserStatePath,st);
                try { FilmsCacheInvalidated?.Invoke(); } catch { }
                if(p.TryGetProperty("preferredAudioLang",out _) || p.TryGetProperty("preferredSubLang",out _))
                    try { _userCustom?.SyncLanguagesFromCinema(st.PreferredAudioLang,st.PreferredSubLang); } catch { }
            }
            return new(true,writes.Count==0?"Saved in UCC for the next playback.":$"Saved. Verified {writes.Count} MPC-HC setting(s).");
        }
        catch(Exception ex)
        {
            bool restored=true;
            while(rollback.TryPop(out var undo))try{undo();}catch{restored=false;}
            return new(false,ex.Message+(restored?"":" Some MPC-HC changes could not be restored. Check player settings."));
        }
    }
}
