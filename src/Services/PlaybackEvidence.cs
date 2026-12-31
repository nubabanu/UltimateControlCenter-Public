using System.Text.Json;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    internal sealed record AudioReading(string Track,string Label,bool Downmix);
    private sealed record AudioFormat(int Channels,int Rate,string Layout,string Format);

    private static AudioFormat? ReadFormat(JsonElement audio)
    {
        if (audio.ValueKind!=JsonValueKind.Object ||
            !audio.TryGetProperty("samplerate",out var hz) || hz.ValueKind!=JsonValueKind.Number || !hz.TryGetInt32(out int rate) ||
            !audio.TryGetProperty("channel-count",out var count) || count.ValueKind!=JsonValueKind.Number || !count.TryGetInt32(out int channels) ||
            !audio.TryGetProperty("channels",out var layout) || layout.ValueKind!=JsonValueKind.String ||
            !audio.TryGetProperty("format",out var format) || format.ValueKind!=JsonValueKind.String ||
            channels is <1 or >64 || rate is <1000 or >1536000 || string.IsNullOrEmpty(layout.GetString()) || string.IsNullOrEmpty(format.GetString()))
            return null;
        return new(channels,rate,layout.GetString()!,format.GetString()!);
    }

    private static bool SelectedTrack(JsonElement track,out int id)
    {
        id=0;
        return track.ValueKind==JsonValueKind.Object && track.TryGetProperty("id",out var identifier) &&
            identifier.ValueKind==JsonValueKind.Number && identifier.TryGetInt32(out id) && id>0 &&
            track.TryGetProperty("selected",out var selected) && selected.ValueKind==JsonValueKind.True;
    }

    internal static AudioReading? ReadAudio(Dictionary<string,JsonElement> live,AvProfile plan,AvOutput output)
    {
        if (!output.InUse || output.Muted || output.Hz<=0 || output.Channels<=0 ||
            !live.TryGetValue("current-ao",out var ao) || ao.ToString()!="wasapi" ||
            !live.TryGetValue("current-tracks/audio",out var track) || !SelectedTrack(track,out int id) ||
            !live.TryGetValue("audio-params",out var audio) || ReadFormat(audio) is not {} input ||
            !live.TryGetValue("audio-out-params",out var sink) || ReadFormat(sink) is not {} actual ||
            !MpvOptionMatches(live,"audio-channels",plan.Layout) ||
            !MpvOptionMatches(live,"audio-normalize-downmix",plan.DownmixHeadroom?"yes":"no"))return null;
        int requested=plan.Layout switch {"stereo"=>2,"5.1"=>6,"7.1"=>8,_=>0};
        if (actual.Channels>output.Channels || requested>0 && (actual.Channels!=requested || actual.Layout!=plan.Layout))
            return null;
        // A shared-mode device may resample internally. Report each stage separately.
        string tag=track.TryGetProperty("lang",out var lang)?lang.ToString():"";
        bool fold=actual.Channels<input.Channels;
        var label=$"Audio {id} {tag} · {input.Layout} {input.Rate} Hz → {actual.Layout} {actual.Rate} Hz · Windows {output.Channels} ch {output.Hz} Hz"+
            (fold?" · downmix":"");
        string source=track.TryGetProperty("external-filename",out var file)?file.ToString():"";
        string stamp=source==""?"":ContentStamp(source);
        if (source!="" && stamp=="")return null;
        return new(Digest(new {id,tag,source,stamp,input,actual}),label,fold);
    }

    internal static bool CaptionsMatch(Dictionary<string,JsonElement> live,string requested,string? sidecar,out string actual)
    {
        bool Read(string name,out int id)
        {
            id=0;
            if (!live.TryGetValue(name,out var prop))return false;
            return prop.ValueKind==JsonValueKind.False ||
                prop.ValueKind==JsonValueKind.Number && prop.TryGetInt32(out id) && id>0;
        }
        actual="unconfirmed";
        if (!Read("sid",out int first) || !Read("secondary-sid",out int second))return false;
        if(first==0)
        {
            actual=second==0?"off":"secondary only";
            return second==0 && requested is "off" or "inherit";
        }
        if (!live.TryGetValue("sub-visibility",out var visible) || visible.ValueKind!=JsonValueKind.True ||
            !live.TryGetValue("current-tracks/sub",out var track) || !SelectedTrack(track,out int id) || id!=first)return false;
        string lang=track.TryGetProperty("lang",out var attr)?attr.ToString().ToLowerInvariant():"";
        if (lang=="" && IsSameTrack(live,sidecar))lang="de";
        if (second!=0 && (!live.TryGetValue("secondary-sub-visibility",out var v) || v.ValueKind!=JsonValueKind.True ||
            !live.TryGetValue("current-tracks/sub2",out var sub2) || !SelectedTrack(sub2,out int id2) || id2!=second))return false;
        actual=$"{(lang==""?"unknown":lang)} #{id}"+(second==0?"":$" + #{second}");
        return requested switch
        {
            "off"=>false, "inherit"=>true, "de"=>lang is "de" or "deu" or "ger",
            "en"=>lang is "en" or "eng","tr"=>lang is "tr" or "tur",
            _=>lang==requested
        };
    }

    private static string CaptionTrack(Dictionary<string,JsonElement> live)
    {
        static string TrackData(JsonElement t)
        {
            if(t.ValueKind!=JsonValueKind.Object)return "";
            string file=t.TryGetProperty("external-filename",out var f)?f.ToString():"";
            return Digest(new {id=t.GetProperty("id").ToString(),file,stamp=file==""?"":ContentStamp(file)});
        }
        return TrackData(live.GetValueOrDefault("current-tracks/sub"))+"."+TrackData(live.GetValueOrDefault("current-tracks/sub2"));
    }

    internal static bool ShouldPauseForLoss(AvProfile active,string priorDefault,IReadOnlyList<AvOutput> outputs)
    {
        if (!active.PauseOnDisconnect) return false;
        if (active.Route!="")return !outputs.Any(o=>o.Id.Equals(active.Route,StringComparison.OrdinalIgnoreCase));
        return priorDefault!="" && !outputs.Any(o=>o.Primary && o.Id==priorDefault);
    }

    // Include the same external audio candidates as playback, including supported dub folders.
    internal static string VideoStamp(string file)
    {
        string video=ContentStamp(file);
        if (video=="")return "";
        try
        {
            string stem=Path.GetFileNameWithoutExtension(file);
            var sidecars=new List<string>();
            foreach(string path in Directory.EnumerateFiles(Path.GetDirectoryName(file)!,stem+".*",SearchOption.TopDirectoryOnly)
                .Where(x=>Path.GetExtension(x).ToLowerInvariant() is ".srt" or ".ass" or ".ssa" or ".sub" or ".idx" or ".sup" or ".vtt")
                .Concat(DetectFilmDubAudioFiles(file).Select(d=>d.FilePath))
                .OrderBy(x=>x,StringComparer.OrdinalIgnoreCase))
            {
                var info=new FileInfo(path);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    info.Directory?.Attributes.HasFlag(FileAttributes.ReparsePoint)==true) return "";
                if(sidecars.Count>=100)return "";
                string content=info.Length<=8388608?AtomicJsonStore.ComputeSha256Hex(File.ReadAllBytes(path)):ContentStamp(path);
                if (content=="") return "";
                sidecars.Add(Path.GetRelativePath(Path.GetDirectoryName(file)!,path)+":"+content);
            }
            return sidecars.Count==0?video:Digest(new {video,sidecars});
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }
}
