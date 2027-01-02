using System.Text;
using System.Text.RegularExpressions;

namespace UltimateControlCenter.Services;

public sealed partial class Wave4SemanticMediaAndHardwareService
{
    // Review metadata only. Never retain the film, audio or subtitle contents here.
    private sealed record SubtitleReview(string Video, string Path, string Stamp, int? Requested,
        int Offset, double Scale, string Result, DateTime Until);

    private static readonly Lock SubtitleGate = CinemaAndSystemService.SubtitleWriteGate;
    private static readonly Dictionary<string, SubtitleReview> SubtitleReviews = [];

    internal static bool ExactSubtitleStem(string video, string sub)
    {
        string stem=Path.GetFileNameWithoutExtension(video);
        if (!CinemaAndSystemService.DoesSidecarStemMatchVideo(sub,stem)) return false;
        string suffix=Path.GetFileNameWithoutExtension(sub)[stem.Length..];
        // Never allow an episode number, second disc or longer edition name as a language suffix.
        return suffix.Length==0 || Regex.IsMatch(suffix,
            @"^[. _-](?:[a-z]{2,3}(?:-[a-z]{2,4})?|german|english|turkish|deutsch|extracted|whisper)(?:[. _-](?:sdh|cc|hi|full|normal|default))?$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    }

    private static bool RegularSrt(string path) => Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetExtension(path),".srt",StringComparison.OrdinalIgnoreCase) &&
        new FileInfo(path) is {Exists:true, Length:>0 and <=8388608} f && !f.Attributes.HasFlag(FileAttributes.ReparsePoint);

    internal static List<string> ExactSubtitles(string video)
    {
        if (!Path.IsPathFullyQualified(video) || !File.Exists(video)) return [];
        string? de=CinemaAndSystemService.GermanSidecar(video);
        return Directory.EnumerateFiles(Path.GetDirectoryName(video)!,"*.srt",SearchOption.TopDirectoryOnly)
            .Where(s=>ExactSubtitleStem(video,s) && RegularSrt(s))
            .OrderByDescending(s=>string.Equals(s,de,StringComparison.OrdinalIgnoreCase))
            .ThenBy(s=>s,StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static string? SelectSubtitle(string video,string? selected)
    {
        var matches=ExactSubtitles(video);
        if (!string.IsNullOrWhiteSpace(selected)) return matches.FirstOrDefault(p=>CinemaAndSystemService.SameAbsoluteFile(selected,p));
        return matches.Count==1 ? matches[0] : matches.FirstOrDefault(p=>
            string.Equals(p,CinemaAndSystemService.GermanSidecar(video),StringComparison.OrdinalIgnoreCase));
    }

    private static string TextFingerprint(string text) => AtomicJsonStore.ComputeSha256Hex(Encoding.UTF8.GetBytes(text));
    private static string Fingerprint(string path) => AtomicJsonStore.ComputeSha256Hex(File.ReadAllBytes(path));
    private static bool OrdinaryFile(string path) => File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static string DecodeSrt(string path,byte[] input) => CinemaAndSystemService.DecodeSubtitleBytesSmart(
        input,Path.GetExtension(Path.GetFileNameWithoutExtension(path)).TrimStart('.').ToLowerInvariant());

    private static object ApplyReviewed(string id,string video,string path,int? requested)
    {
        lock(SubtitleGate)
        {
            if (!SubtitleReviews.Remove(id,out var plan) || DateTime.UtcNow>=plan.Until ||
                !CinemaAndSystemService.SameAbsoluteFile(video,plan.Video) || !CinemaAndSystemService.SameAbsoluteFile(path,plan.Path) ||
                plan.Requested!=requested || plan.Stamp!=CinemaAndSystemService.SidecarStamp(video,path))
                return new {ok=false,message="The file, shift or review has changed. Preview it again before saving."};
            string result=UniversalSubtitleMatchAndSyncEngine.TransformSrtTimestampsLinear(
                DecodeSrt(path,File.ReadAllBytes(path)),plan.Scale,plan.Offset);
            if (TextFingerprint(result)!=plan.Result) return new {ok=false,message="The reviewed text has changed. Preview again."};
            string first=path+".ucc_align_bak";
            string receipt=first+".sha256";
            bool prior=File.Exists(first);
            if (prior && !MatchesReceipt(path,first,receipt))
                return new {ok=false,message="A previous alignment backup cannot be verified against this file. Review both files before editing."};
            // Recover an interrupted previous save before staging another version.
            if (prior && !MatchesPair(path,first,receipt))
                File.Move(receipt+".pending",receipt,true);
            string latest=prior ? first+"."+Guid.NewGuid().ToString("N") : first;
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            string pending=temp+".sha256";
            try
            {
                File.WriteAllText(temp,result,new UTF8Encoding(true));
                string after=Fingerprint(temp);
                if (TextFingerprint(File.ReadAllText(temp))!=plan.Result) throw new IOException("Staged subtitle verification failed.");
                File.WriteAllText(pending,after+" "+Fingerprint(prior?first:path));
                if (!RegularSrt(path) || plan.Stamp!=CinemaAndSystemService.SidecarStamp(video,path))
                    return new {ok=false,message="The film or subtitle changed while saving. Review the current file."};
                ReplaceWithPendingReceipt(temp,path,latest,pending,receipt);
                try
                {
                    if (Fingerprint(path)!=after) throw new IOException("Subtitle readback differs from the preview.");
                    File.Move(receipt+".pending",receipt,true);
                }
                catch
                {
                    if (File.Exists(latest) && Fingerprint(path)==after) File.Replace(latest,path,null);
                    throw;
                }
                return new {ok=true,dryRun=false,subPath=path,fileName=Path.GetFileName(path),appliedShiftMs=plan.Offset,
                    appliedFpsScale=plan.Scale,backupPath=first,hasBackup=true,message=$"Saved {Path.GetFileName(path)} with {plan.Offset:+#;-#;0} ms at {plan.Scale:0.######}×. The original is available for restore."};
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
                if (File.Exists(pending)) File.Delete(pending);
            }
        }
    }

    // Stage both expected hashes at a deterministic path before changing the subtitle.
    // A restart on either side of Replace leaves one verifiable receipt.
    internal static void ReplaceWithPendingReceipt(string temp,string path,string latest,string pending,string receipt)
    {
        File.Move(pending,receipt+".pending",true);
        File.Replace(temp,path,latest);
    }

    private static bool MatchesReceipt(string path,string backup,string receipt) =>
        MatchesPair(path,backup,receipt) || MatchesPair(path,backup,receipt+".pending");

    private static bool MatchesPair(string path,string backup,string receipt) =>
        OrdinaryFile(backup) && OrdinaryFile(receipt) && new FileInfo(backup).Length is >0 and <=8388608 &&
        new FileInfo(receipt).Length <256 && File.ReadAllText(receipt)==Fingerprint(path)+" "+Fingerprint(backup);

    public object RollbackAlignedSubtitle(string subPath)
    {
        lock(SubtitleGate)
        {
            string backup=subPath+".ucc_align_bak";
            string receipt=backup+".sha256";
            if (!RegularSrt(subPath) || !MatchesReceipt(subPath,backup,receipt))
                return new {ok=false,message="The subtitle or backup has changed, or this older backup has no verification record. Neither file was overwritten."};
            string original=Fingerprint(backup);
            string preserved=backup+"."+Guid.NewGuid().ToString("N");
            File.Replace(backup,subPath,preserved);
            if (Fingerprint(subPath)!=original) return new {ok=false,message="Restore readback failed. Both versions were retained for inspection."};
            foreach(string record in new[] {receipt,receipt+".pending"})
                try {File.Delete(record);} catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { /* Superseded receipt. */ }
            _cinema?.InvalidateFilmsCache();
            return new {ok=true,subPath,message=$"Restored and verified the original {Path.GetFileName(subPath)}."};
        }
    }

    // Each pair is [cue seconds, dialogue seconds]. A held-out middle pair
    // guards against different edits, which a linear stretch cannot correct.
    internal static (double Scale,int Offset)? DialogueFit(double[][] pairs,double start,double end)
    {
        if(pairs.Length!=3 || pairs.Any(p=>p is not {Length:2} || p.Any(v=>!double.IsFinite(v)||v<0||v>86400)))return null;
        var a=pairs[0];var b=pairs[1];var c=pairs[2];
        if(end<=start || a[0]<start-1 || c[0]>end+1 || c[0]-a[0]<Math.Max(5,(end-start)*0.60)
            || b[0]-a[0]<(end-start)*0.15 || c[0]-b[0]<(end-start)*0.15)return null;
        double scale=(c[1]-a[1])/(c[0]-a[0]), offset=a[1]-scale*a[0];
        if(scale is <0.9 or >1.1 || Math.Abs(offset)>120 || Math.Abs(scale*b[0]+offset-b[1])>0.35)return null;
        return (scale,(int)Math.Round(offset*1000));
    }

    public async Task<object> AutoAlignSubtitleAsync(string videoPathOrFolder,string? subPath=null,int? manualShiftMs=null,
        bool dryRun=true,CancellationToken ct=default,string? reviewId=null,int? referenceIndex=null,double[][]? anchors=null)
    {
        string video=ResolveVideoFile(videoPathOrFolder);
        if (string.IsNullOrWhiteSpace(video) || !File.Exists(video)) return new {ok=false,message="Select the video to align."};
        string? path=SelectSubtitle(video,subPath);
        if (path==null) return new {ok=false,message="Choose a full SRT with the same title or episode filename. No unambiguous match was found."};
        ct.ThrowIfCancellationRequested();
        if (!dryRun)
        {
            var applied=ApplyReviewed(reviewId??"",video,path,manualShiftMs);
            _cinema?.InvalidateFilmsCache();
            return applied;
        }
        string stamp=CinemaAndSystemService.SidecarStamp(video,path);
        string raw=DecodeSrt(path,await File.ReadAllBytesAsync(path,ct));
        var cues=ParseSrtCues(raw);
        if (cues.Count==0 || raw.Contains('\ufffd')) return new {ok=false,message="Cannot read the complete SRT. Review the file encoding and timestamps."};
        CinemaTiming.Fit? fit=null;
        int offset=manualShiftMs??0;
        double scale=1;
        string method="Manual offset";
        if (anchors!=null)
        {
            if(manualShiftMs!=null || DialogueFit(anchors,cues[0].StartMs/1000d,cues[^1].EndMs/1000d) is not {} correction)
                return new {ok=false,message="Use three widely spaced dialogue checks. Inconsistent timing may mean a different edit. No changes made."};
            (scale,offset)=correction;
            method="Three dialogue checks. Check scenes between the markers before saving.";
        }
        else if (manualShiftMs is null)
        {
            if (_cinema==null) return new {ok=false,message="The cinema service is unavailable."};
            var media=await _cinema.ProbeAvAsync(video);
            var track=referenceIndex.HasValue?media.Subs.FirstOrDefault(t=>!t.Partial && t.Index==referenceIndex):
                CinemaAndSystemService.TimingReference(media.Subs,CinemaAndSystemService.SidecarLanguage(video,path));
            if (track==null) return new {ok=false,message="No full embedded timing reference. Use a manual offset after checking dialogue."};
            method=$"{track.Language} {track.Codec} #{track.Index}";
            var marks=await UniversalSubtitleMatchAndSyncEngine.ExtractEmbeddedSubtitlePacketTimestampsMsAsync(
                _runner,video,track.Index,track.Codec=="hdmv_pgs_subtitle");
            fit=CinemaTiming.MeasureWithCoverage(cues.Select(c=>c.StartMs),marks,media.DurationSeconds);
            if (!fit.Reliable) return new {ok=fit.Reason=="already-aligned",hasChange=false,dryRun,fit,subPath=path,method,
                message=fit.Reason=="already-aligned"?"Already aligned on the tested cues. No change needed.":
                $"Timing could not be verified ({fit.Reason}). Keep the existing timing or preview a manual offset."};
            offset=fit.DelayMs;
            scale=fit.Speed;
            method=$"{track.Language} {track.Codec} #{track.Index}. Held-out matches {fit.Before} → {fit.After} of {fit.Samples}.";
        }
        if (Math.Abs((long)offset)>120000) return new {ok=false,message="Choose a shift within two minutes."};
        if (offset==0 && scale==1) return new {ok=true,dryRun,hasChange=false,message="No timing change requested."};
        string changed=UniversalSubtitleMatchAndSyncEngine.TransformSrtTimestampsLinear(raw,scale,offset);
        var after=ParseSrtCues(changed);
        if (after.Count!=cues.Count || after.Where((c,i)=>c.Text!=cues[i].Text ||
            c.StartMs!=(long)Math.Round(cues[i].StartMs*scale)+offset || c.EndMs!=(long)Math.Round(cues[i].EndMs*scale)+offset).Any())
            return new {ok=false,message="The requested shift would clip, drop or alter a cue. No file was written."};
        if (stamp!=CinemaAndSystemService.SidecarStamp(video,path)) return new {ok=false,message="Source changed during review. Preview again."};
        string id=Guid.NewGuid().ToString("N");
        lock(SubtitleGate)
        {
            foreach(var k in SubtitleReviews.Where(x=>x.Value.Until<=DateTime.UtcNow).Select(x=>x.Key).ToList()) SubtitleReviews.Remove(k);
            if (SubtitleReviews.Count>=512) SubtitleReviews.Remove(SubtitleReviews.Keys.First());
            SubtitleReviews[id]=new(video,path,stamp,manualShiftMs,offset,scale,TextFingerprint(changed),DateTime.UtcNow.AddMinutes(30));
        }
        string ending=fit?.LaterReferences>4?$" Check the ending for {fit.LaterReferences} later reference cues.":"";
        return new {ok=true,dryRun=true,hasChange=true,reviewId=id,subPath=path,fileName=Path.GetFileName(path),recommendedShiftMs=offset,
            appliedFpsScale=scale,method,fit,cueCount=cues.Count,hasBackup=File.Exists(path+".ucc_align_bak"),
            message=$"{Path.GetFileName(path)} · {offset:+#;-#;0} ms at {scale:0.######}× across {cues.Count} cues. {method}{ending}"};
    }
}
