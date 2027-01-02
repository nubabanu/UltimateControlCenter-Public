using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualBasic.FileIO;

namespace UltimateControlCenter.Services;

public sealed partial class CinemaAndSystemService
{
    internal static string FilmPathId(string path) => Convert.ToHexString(
        MD5.HashData(Encoding.UTF8.GetBytes(NormalizeCatalogJunctionPath(path).ToLowerInvariant())))[..12].ToLowerInvariant();

    internal sealed record RemovalPlan(string Target, string[] Files, string Stamp, string[] Folders);

    private static void CheckOrdinaryPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Choose the original file or folder, not a link.");
    }

    internal static RemovalPlan PlanRemoval(string video, string mode)
    {
        if (mode is not ("fileOnly" or "folder" or "fileAndSidecars") ||
            !Path.IsPathFullyQualified(video) || !VideoExts.Contains(Path.GetExtension(video)) || !File.Exists(video))
            throw new IOException("Select the original local film file.");
        video = Path.GetFullPath(video);
        string folder = Path.GetDirectoryName(video)!;
        CheckOrdinaryPath(video);
        CheckOrdinaryPath(folder);
        List<string> files = [video];
        List<string> directories = [];
        if (mode == "folder")
        {
            if (IsProtectedLibraryRoot(folder)) throw new IOException("Safety blocked deleting protected library root.");
            void Visit(string directory)
            {
                directories.Add(directory);
                foreach (string child in Directory.EnumerateFileSystemEntries(directory))
                {
                    CheckOrdinaryPath(child);
                    if (Directory.Exists(child)) Visit(child);
                    else if (!SameAbsoluteFile(child,video))
                    {
                        if (VideoExts.Contains(Path.GetExtension(child))) throw new IOException("This folder contains another video. Choose video only.");
                        files.Add(child);
                    }
                }
            }
            Visit(folder);
        }
        else if (mode == "fileAndSidecars") files.AddRange(FindMatchingSidecarsInDirectory(video));
        var paths = files.Order(StringComparer.Ordinal).ToArray();
        var rows = paths.Select(path => {
            CheckOrdinaryPath(path);
            var info = new FileInfo(path);
            return new { path, info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc };
        }).ToArray();
        var stamp = AtomicJsonStore.ComputeSha256Hex(JsonSerializer.SerializeToUtf8Bytes(
            new { video, mode, rows, folders = directories.Order(StringComparer.Ordinal) }));
        return new(mode == "folder" ? folder : video, paths, stamp, directories.OrderByDescending(x=>x.Length).ToArray());
    }

    public object DeleteFilmSafely(string filmId, string pathOrFolder, string mode = "fileOnly",
        string? explicitFilePath = null, string? confirmedStamp = null)
    {
        int moved = 0;
        try
        {
            if (mode == "folder" && IsProtectedLibraryRoot(pathOrFolder))
                return new { ok=false, message="Safety blocked deleting protected library root." };
            string file = string.IsNullOrWhiteSpace(explicitFilePath) ? pathOrFolder : explicitFilePath;
            if (string.IsNullOrEmpty(filmId) || !GetFilms(false,false,true).Any(f =>
                    f.Id == filmId && SameAbsoluteFile(f.FilePath,file)))
                return new { ok=false, message="Film or location changed. Reload the library." };
            var plan = PlanRemoval(file, mode);
            if (string.IsNullOrEmpty(confirmedStamp))
                return new { ok=true, preview=true, plan.Target, plan.Files, plan.Folders, plan.Stamp };
            if (plan.Stamp != confirmedStamp)
                return new { ok=false, message="Files changed. Review the current list again." };
            // Never hand the shell a directory tree. A new file must survive even
            // if it arrives after the plan was validated and before cleanup.
            foreach (string path in plan.Files.OrderBy(path => SameAbsoluteFile(path,file)))
            {
                CheckOrdinaryPath(path);
                foreach(var directory in plan.Folders.Where(dir=>path.StartsWith(dir+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
                    CheckOrdinaryPath(directory);
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
                if (File.Exists(path)) throw new IOException("File is still present.");
                moved++;
            }
            foreach(string directory in plan.Folders)
            {
                CheckOrdinaryPath(directory);
                Directory.Delete(directory,recursive:false);
            }
            return new { ok=true, filmId, moved, message=$"Requested recycling for {moved} file(s). Check the Windows Recycle Bin." };
        }
        catch (Exception ex)
        {
            return new { ok=false, moved, message=$"Removal stopped after {moved} file(s). {ex.Message}" };
        }
        finally
        {
            if (moved > 0) InvalidateFilmsCache();
        }
    }

    internal static void CopyEditionState(CinemaUserState state, string source, string destination)
    {
        void Copy<T>(Dictionary<string,T> values)
        {
            if (values.TryGetValue(source,out var value)) values.TryAdd(destination,value);
        }
        // Keep an existing edition's complete history together.
        if(!state.WatchStatus.ContainsKey(destination) && !state.ResumeAt.ContainsKey(destination) &&
           !state.Watched.Contains(destination) && !state.AutoFinished.Contains(destination) &&
           !state.LastWatchedTs.ContainsKey(destination) && !state.ProgressPct.ContainsKey(destination))
        {
            Copy(state.ResumeAt);
            Copy(state.WatchStatus);
            Copy(state.HistoryAfterTs);
            Copy(state.LastWatchedTs);
            Copy(state.ProgressPct);
            if (state.Watched.Contains(source)) state.Watched.Add(destination);
            if (state.AutoFinished.Contains(source)) state.AutoFinished.Add(destination);
        }
        Copy(state.WifeScores);
        Copy(state.HusbandScores);
        Copy(state.Notes);
        Copy(state.SubLangOverrides);
        Copy(state.AudioLangOverrides);
        Copy(state.DualSubOverrides);
        if (state.Watchlist.Contains(source)) state.Watchlist.Add(destination);
    }

    private void TryRemoveStagedMedia(string path)
    {
        try { File.Delete(path); }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { _runner.Log("Cinema", $"Temporary media cleanup failed: {ex.Message}"); }
    }

    private sealed record AudioInfo(int Index, string Codec, string Lang, string Title, int Channels, bool Default, string Flags);
    private sealed record StreamInfo(AudioInfo[] Audio, string[] Video, string[] Subs, double Seconds);

    // Matroska may rewrite ISO 639-2/T tags to their equivalent 639-2/B code.
    internal static string CanonicalAudioTag(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        null or "" => "und", "deu"=>"ger", "fra"=>"fre", "nld"=>"dut", "zho"=>"chi",
        "sqi"=>"alb", "hye"=>"arm", "eus"=>"baq", "mya"=>"bur", "ces"=>"cze",
        "kat"=>"geo", "ell"=>"gre", "isl"=>"ice", "mkd"=>"mac", "mri"=>"mao",
        "msa"=>"may", "fas"=>"per", "ron"=>"rum", "slk"=>"slo", "bod"=>"tib", "cym"=>"wel",
        var code=>code
    };

    private async Task<StreamInfo> ReadStreamsAsync(string file)
    {
        var result = await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,
            ["-v","error","-protocol_whitelist","file","-of","json","-show_streams","-show_format",file], 15000);
        if (!result.Ok || JsonNode.Parse(result.StdOut)?["streams"] is not JsonArray streams)
            throw new InvalidDataException("Cannot verify streams. Check the file and FFprobe installation.");
        var root = streams.Parent!;
        var audio = streams.OfType<JsonObject>().Where(s=>s["codec_type"]?.ToString()=="audio")
            .Select((s,index)=>new AudioInfo(index,s["codec_name"]?.ToString()??"",
                CanonicalAudioTag(s["tags"]?["language"]?.ToString()), s["tags"]?["title"]?.ToString()??"",
                s["channels"]?.GetValue<int>()??0,s["disposition"]?["default"]?.ToString()=="1",
                string.Join(",",(s["disposition"] as JsonObject ?? new JsonObject()).Where(p=>p.Key!="default" && p.Value?.ToString()=="1")
                    .Select(p=>p.Key).Order(StringComparer.Ordinal)))).ToArray();
        string[] Codecs(string kind) => streams.OfType<JsonObject>().Where(s=>s["codec_type"]?.ToString()==kind)
            .Select(s=>s["codec_name"]?.ToString()??"").ToArray();
        double.TryParse(root["format"]?["duration"]?.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double seconds);
        return new(audio,Codecs("video"),Codecs("subtitle"),seconds);
    }

    public async Task<object> ImportFilmDubAudioAsync(string pathOrFolder, string? lang, string? sourceFileName,
        Stream? uploadStream=null, string? sourcePath=null, int? audioIndex=null)
    {
        string video = ResolveRealVideoFile(pathOrFolder);
        string ext = Path.GetExtension(sourceFileName ?? sourcePath ?? "");
        if (!File.Exists(video) || !SameAbsoluteFile(video,pathOrFolder) || !SubLangMap.ContainsKey(lang??"") ||
            (!VideoExts.Contains(ext) && !DubAudioExts.Contains(ext)))
            return new {ok=false,message="Choose a local film, supported source file and language."};
        var (code,iso,_) = NormalizeSubLang(lang);
        string destination = Path.ChangeExtension(video,$"{code}.dub.mka");
        string donor = Path.Combine(Path.GetTempPath(),$"ucc-{Guid.NewGuid():N}{ext}");
        string temp = destination + $".{Guid.NewGuid():N}.tmp.mka";
        try
        {
            if (File.Exists(destination) || DetectFilmDubAudioFiles(video).Any(d=>d.Lang.Equals(code,StringComparison.OrdinalIgnoreCase)))
                return new {ok=false,message="A dub for this language exists. Existing audio was kept."};
            string input;
            if (uploadStream!=null)
            {
                await using var target = new FileStream(donor,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true);
                await uploadStream.CopyToAsync(target);
                input = donor;
            }
            else if (File.Exists(sourcePath)) input = sourcePath;
            else return new {ok=false,message="No source audio was received."};
            var probe = await ReadStreamsAsync(input);
            if (probe.Audio.Length==0) return new {ok=false,message="No audio streams found."};
            if (audioIndex==null && probe.Audio.Length>1)
                return new {ok=false,choose=true,tracks=probe.Audio,message="Select the source audio track."};
            int index=audioIndex??0;
            if (index<0 || index>=probe.Audio.Length) return new {ok=false,message="That audio stream is unavailable."};
            var audio=probe.Audio[index];
            if (audio.Lang is not ("und" or "") && !LanguageMatches(audio.Lang,code))
                return new {ok=false,message=$"Source audio is tagged {audio.Lang}. Check the requested language."};
            var job = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe,
                ["-n","-v","error","-protocol_whitelist","file","-i",input,"-map",$"0:a:{index}","-c:a","copy",
                 "-metadata:s:a:0",$"language={iso}",temp],180000);
            if (!job.Ok || (await ReadStreamsAsync(temp)).Audio is not [var saved] || saved.Codec!=audio.Codec)
                return new {ok=false,message="Could not verify the extracted dub."};
            File.Move(temp,destination,false);
            InvalidateFilmsCache();
            var dubs=DetectFilmDubAudioFiles(video);
            return new {ok=true,lang=code,savedPath=destination,dubFiles=dubs,externalDubLangs=dubs.Select(d=>d.Lang.ToUpperInvariant()),
                message="Dub attached. Playback preference unchanged. Check language and timing before merging."};
        }
        catch (Exception ex) { return new {ok=false,message=$"Dub import failed. {ex.Message}"}; }
        finally
        {
            TryRemoveStagedMedia(temp);
            TryRemoveStagedMedia(donor);
        }
    }

    internal static bool LanguageMatches(string? tag,string language)
    {
        string prefix=(tag??"").Trim().Split('-','_')[0].ToLowerInvariant();
        return prefix.Equals(language,StringComparison.OrdinalIgnoreCase) ||
            (SubLangMap.TryGetValue(language,out var info) && CanonicalAudioTag(prefix)==CanonicalAudioTag(info.Iso3)) ||
            (language=="zh" && CanonicalAudioTag(prefix)=="chi");
    }

    private static string DubDestination(string video, string lang) =>
        Path.ChangeExtension(video,Path.GetExtension(video).Equals(".mkv",StringComparison.OrdinalIgnoreCase) ? $"{lang}.dubbed.mkv" : "mkv");

    public async Task<object> MuxFilmDubAudioToMkvAsync(string pathOrFolder, string? dubFilePath = null,
        string? lang = null, bool confirmed = false)
    {
        string video = ResolveRealVideoFile(pathOrFolder);
        if (!File.Exists(video) || !SameAbsoluteFile(video,pathOrFolder))
            return new {ok=false,message="Select the exact local video file."};
        var chosen = DetectFilmDubAudioFiles(video).FirstOrDefault(d=>SameAbsoluteFile(dubFilePath,d.FilePath));
        if (chosen == null || !string.Equals(chosen.Lang,lang,StringComparison.OrdinalIgnoreCase))
            return new {ok=false,message="That dub is unavailable or has changed. Select it again."};
        var (code,iso,label) = NormalizeSubLang(chosen.Lang);
        string output = DubDestination(video,code);
        string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp.mkv";
        try
        {
            CheckOrdinaryPath(video);
            CheckOrdinaryPath(chosen.FilePath);
            if (File.Exists(output)) return new {ok=false,message="Destination already exists. Existing files were kept."};
            if (!confirmed) return new {ok=true,preview=true,output,source=video,dub=chosen.FilePath};
            var input = await ReadStreamsAsync(video);
            var dub = await ReadStreamsAsync(chosen.FilePath);
            if (dub.Audio.Length != 1 || input.Video.Length == 0 || input.Seconds <= 0 ||
                dub.Seconds <= 0 || Math.Abs(input.Seconds-dub.Seconds)>Math.Max(5,input.Seconds*0.01))
                return new {ok=false,message="Check the dub. The track count or runtime does not match this cut."};
            int n=input.Audio.Length;
            var mux = await _runner.RunProcessAsync(ProcessRunner.FfmpegExe,
                ["-n","-v","error","-i",video,"-i",chosen.FilePath,"-map","0","-map","1:a:0","-c","copy",
                 "-disposition:a","-default",$"-metadata:s:a:{n}",$"language={iso}",$"-metadata:s:a:{n}",$"title={label} dub",
                 $"-disposition:a:{n}","default",temp],360000);
            if (!mux.Ok) return new {ok=false,message="Could not create the MKV. Originals were kept."};
            var check = await ReadStreamsAsync(temp);
            if (!check.Video.SequenceEqual(input.Video) || !check.Subs.SequenceEqual(input.Subs) ||
                check.Audio.Length != n+1 || !check.Audio.Take(n).SequenceEqual(input.Audio.Select(a=>a with {Default=false})) ||
                check.Audio[n].Codec != dub.Audio[0].Codec || !check.Audio[n].Default || check.Audio[n].Lang != CanonicalAudioTag(iso) ||
                Math.Abs(check.Seconds-input.Seconds)>Math.Max(2,input.Seconds*0.001))
                return new {ok=false,message="Stream or duration verification failed. Originals were kept."};
            File.Move(temp,output,false);
            InvalidateFilmsCache();
            string newFilmId = FilmPathId(output);
            try
            {
                lock (_cinemaSettingsLock)
                {
                    var st=ReadCinemaSnapshot();
                    CopyEditionState(st,FilmPathId(video),newFilmId);
                    SaveCinemaUserState(st);
                }
            }
            catch(Exception)
            {
                return new {ok=true,warning=true,muxedPath=output,newFilmId,message="MKV saved. Diary copy failed. The original film and diary remain available."};
            }
            return new {ok=true,muxedPath=output,newFilmId,message="New MKV verified. Originals kept. Check lip sync during playback."};
        }
        catch(Exception ex) { return new {ok=false,message=$"Could not create a new MKV. {ex.Message}"}; }
        finally { TryRemoveStagedMedia(temp); }
    }
}
