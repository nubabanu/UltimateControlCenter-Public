using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UltimateControlCenter.Services;

public sealed record ExperienceRequest(string Kind,string Id="",string Action="inspect",string Goal="auto",
    string Scope="title",string Revision="",AvProfile? Profile=null,int Seconds=15,int Wait=0,int MinFps=0,
    int MaxDrops=0,int MaxSyncMs=80,string Label="A",int Threshold=35,string? MatchFile=null,string SessionId="",double VolumePct=85,bool Confirmed=false,string KitId="",int? MemoryTargetMt=null);

public sealed record ExperienceTitle(string Id,string Title,string File,JsonObject? Game=null);

public sealed partial class CinemaAndSystemService
{
    internal static AvProfile PowerPolicy(AvProfile p,bool battery) => battery && p.ConserveBattery && p.Session!="off"
        ? p with {Session="off",Gpu="keep",PaceSession=false} : p;

    internal static AvProfile Recommend(string kind,string goal,AvProfile p,HardwareTierProfile hw,AvScreen screen,
        bool competitive,bool legacy,bool battery)
    {
        if(kind!="game" && goal is "night" or "voice")return p with {Dynamics=goal};
        if(kind!="game")
            return p with {Picture="auto",Presentation="auto",Peak=0,Scaling="auto",Banding=goal=="clean"?"yes":"no",
                InputCurve="auto",InputRange="auto",InputMatrix="auto",InputPrimaries="auto",
                Contrast=0,Gamma=0,Saturation=0,Layout="auto-safe",Route="",Dynamics="original"};
        // Resolve automatic settings at launch. A saved goal must survive switching
        // displays, moving between battery and AC, and adding a different game.
        bool budget=hw.VramGb is >0 and <6 || !hw.IsDiscreteGpu;
        return p with {
            Session=goal switch {"quiet"=>"off","latency"=>"responsive","auto"=>"auto",_=>"balanced"},
            Gpu=goal=="quiet"?"keep":"auto",
            Quality=goal switch {"latency"=>"high_fps","detail" when !budget=>"quality","auto"=>"optimal",_=>"balanced"},
            Upscale=legacy || goal=="auto"?"inherit":budget && screen.Width>=2560?"quality":goal=="detail"?"native":"inherit",
            TargetFps=0,PaceSession=false,SyncHdr=screen.Hdr==true,Peak=0
        };
    }

    internal static string? AudioFilter(string mode) => mode switch {
        "night"=>"@ucc-audio:lavfi=[acompressor=threshold=0.125:ratio=4:attack=15:release=250]",
        "voice"=>"@ucc-audio:lavfi=[volume=-3dB,equalizer=f=2200:t=q:w=1:g=3]",
        _=>null
    };

    internal static string? SiblingMp3(string file)
    {
        if (Path.GetExtension(file).ToLowerInvariant() is not (".wav" or ".flac") ||
            !Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal) ||
            UniversalPlatformResolver.ShouldSkipSleepingStorage(file)) return null;
        try
        {
            var original = new FileInfo(file);
            const FileAttributes skip = FileAttributes.Offline | FileAttributes.ReparsePoint;
            if (!original.Exists || (original.Attributes & skip) != 0 || !EmptyMediaHeader(file)) return null;
            for (var dir = original.Directory; dir != null; dir = dir.Parent)
                if ((dir.Attributes & skip) != 0) return null;
            string leaf = Path.GetFileNameWithoutExtension(original.Name);
            var alternatives = original.Directory!.EnumerateFiles("*.mp3")
                .Where(x => x.Extension.Equals(".mp3",StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileNameWithoutExtension(x.Name).Equals(leaf,StringComparison.Ordinal))
                .Take(2).ToArray();
            if (alternatives.Length != 1 || (alternatives[0].Attributes & skip) != 0 || alternatives[0].Length < 4096) return null;
            return alternatives[0].FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private async Task<string?> DecodedAlternativeAsync(string file, AvProfile p)
    {
        if (!p.LocalMp3Fallback || !File.Exists(ProcessRunner.FfprobeExe) || SiblingMp3(file) is not string path) return null;
        string original = ContentStamp(file), candidate = ContentStamp(path);
        if (original == "" || candidate == "") return null;
        var probe = await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,
            ["-v","error","-select_streams","a:0","-read_intervals","%+1","-show_entries",
             "stream=codec_name:frame=nb_samples","-of","json",path],5000,logActivity:false);
        if (!probe.Ok || !string.IsNullOrWhiteSpace(probe.StdErr)) return null;
        try
        {
            var json = JsonNode.Parse(probe.StdOut);
            return json?["streams"]?[0]?["codec_name"]?.ToString() == "mp3" &&
                json["frames"] is JsonArray samples && samples.Count(x => x?["nb_samples"]?.GetValue<int>() > 0) >= 3 &&
                original == ContentStamp(file) && candidate == ContentStamp(path) ? path : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    internal static string TrackStamp(string original, string source)
    {
        var before = ContentStamp(original);
        if (before == "" || original == source) return before;
        var actual = ContentStamp(source);
        return actual == "" ? "" : Digest(new { before, actual, alternate = AvKey("music",source) });
    }

    public async Task<object> MusicIntentAsync(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file)) return new {ok=false};
        var setting = ActiveRules(AvKey("music",file),ScreenNow(),Outputs());
        bool empty = EmptyMediaHeader(file);
        string? alternative = empty ? await DecodedAlternativeAsync(file,setting) : null;
        bool required=DedicatedAudio(setting);
        bool hasPlayer=File.Exists(ProcessRunner.MpvExe);
        if(required && setting.MusicEngine=="browser")
            return new {ok=false,message="Browser playback cannot apply this profile. Choose Automatic or mpv for the selected output and filters."};
        bool direct=required || setting.MusicEngine=="direct" || setting.MusicEngine=="auto" && hasPlayer;
        if(direct && !hasPlayer)return new {ok=false,message="mpv is required for these output settings. Open Companion Tools to install it."};
        return new {ok=true,setting.Dynamics,setting.LegacyMusicChain,empty,alternative,setting.MusicEngine,
            key=AvKey("music",file),file,external=direct,required};
    }

    private async Task<object?> AudioMetadata(string file)
    {
        if(!File.Exists(ProcessRunner.FfprobeExe))return null;
        var proc=await _runner.RunProcessAsync(ProcessRunner.FfprobeExe,
            ["-v","error","-select_streams","a:0","-show_entries","stream=sample_rate,channels,codec_name,bits_per_raw_sample,channel_layout","-of","json",file],7000,logActivity:false);
        return proc.Ok?JsonNode.Parse(proc.StdOut)?["streams"]?.AsArray().FirstOrDefault():null;
    }
    private IEnumerable<ExperienceTitle> Library(string kind,GamesCoopAndOverlaysService games,TvSeriesService series,
        CollectionsAndMusicDlService music,MusicAndQobuzService ost,bool passive=false)
    {
        if(kind=="game")
        {
            foreach(var x in passive?games.BenchmarkSnapshot():games.GetAllGames())
                if(x["isInstalled"]?.GetValue<bool>()==true && x["exe"]?.ToString() is {Length:>0} file)
                    yield return new(x["id"]?.ToString()??"",x["name"]?.ToString()??"",file,x);
        }
        else if(kind=="film")
        {
            foreach(var f in GetFilms())yield return new(f.Id,f.Title,f.FilePath);
        }
        else if(kind=="tv")
        {
            foreach(var e in series.GetAllLocalEpisodesForCast(int.MaxValue))
                yield return new(AvKey(kind,e.FilePath),e.SeriesTitle+" · "+e.EpisodeCode,e.FilePath);
        }
        else
        {
            foreach(var t in music.GetRawLocalTracks())
                if(!string.IsNullOrEmpty(t.FilePath))yield return new(AvKey(kind,t.FilePath),t.Artist+" · "+t.Title,t.FilePath);
            foreach(var album in ost.GetOstAlbums(false))
                foreach(var t in album.Tracks)
                    yield return new(AvKey(kind,t.FilePath),album.AlbumTitle+" · "+t.Title,t.FilePath);
        }
    }

    internal static async Task<object> LiveResourcesAsync(GameMetricsOverlayService metrics,CancellationToken ct)
    {
        return await Task.Run(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var player=await ReadPlayerActivityAsync(ActiveProcessSnapshotService.Shared.GetSnapshot(250));
            ct.ThrowIfCancellationRequested();
            var processes=LiveProcessAccounting.Read();
            var gpu=LiveGpuAccounting.Read();
            var s=metrics.SampleLivePanel();
            long tick=Environment.TickCount64;
            // Panel readings are independent of trial eligibility. Keep valid edge readings
            // when a driver has no hotspot sensor and never timestamp fallback registry values.
            var live=s.PanelReading(tick);
            static double? Temperature(double? c)=>GameMetricsOverlayService.ValidThermalReading(c)?c:null;
            bool sensors=s.HwInfoConnected && !s.HwInfoSm2Expired && s.HwInfoSource=="sm2_shared_memory" && s.HwInfoReadAtTick>0 && tick-s.HwInfoReadAtTick is >=0 and <=5000;
            bool frames=s.IsGameActive && s.MeasurementTick>0 && tick-s.MeasurementTick is >=0 and <=3000;
            return new {ok=true,checkedUtc=DateTime.UtcNow,processes,gpu,player,telemetry=new
            {
                s.TelemetryBackend,s.GpuVendor,s.PrimaryGpuName,s.DisplayLabel,
                GpuPowerSource=live?.GpuPowerW==null ? "" : live.AdlConnected ? "AMD ASIC" : "NVIDIA NVML",
                s.RtssConnected,s.HwInfoConnected,s.HwInfoSource,s.HwInfoSm2Expired,s.AdlConnected,s.NvmlConnected,
                native=live==null?null:new {GpuTemp=Temperature(live.GpuEdgeTemp),GpuHotSpot=Temperature(live.GpuHotSpotTemp),
                    GpuMemTemp=Temperature(live.GpuMemTemp),live.GpuFanRpm,live.GpuFanPct,GpuPower=live.GpuPowerW,
                    GpuUtil=live.GpuUtilPct,live.GpuVoltageMv,GpuClock=live.GpuCoreMhz,GpuMemClockMhz=live.GpuMemMhz,
                    live.PcieGen,live.PcieLanes,live.VramTotalGb,live.VramUsedGb},
                board=sensors?new {s.CpuTemp,s.CpuPpt,s.CpuFan1,s.CpuPump,s.CpuVcore,s.Rail12V,s.CpuVrmTemp,s.RamTemp,
                    s.PptLimitPct,s.ThermalLimitPct,s.TdcLimitPct,s.EdcLimitPct,s.WheaErrors}:null,
                game=frames?new
                {
                    LiveFps=s.LiveFps>0?s.LiveFps:(double?)null,
                    FrameMs=s.FrameMs>0?s.FrameMs:(double?)null,
                    AvgFps=s.SessionFrames>0 && s.AvgFps>0?s.AvgFps:(double?)null,
                    Low1Fps=s.SessionFrames>0 && s.Low1Fps>0?s.Low1Fps:(double?)null,
                    Low01Fps=s.SessionFrames>0 && s.Low01Fps>0?s.Low01Fps:(double?)null,
                    P99Ms=s.SessionFrames>0 && s.P99Ms>0?s.P99Ms:(double?)null,
                    Stutters=s.SessionFrames>0?s.Stutters:(int?)null,
                    s.FrameSource
                }:null
            }};
        },ct);
    }

    public async Task<object> ExperienceAsync(ExperienceRequest r,GamesCoopAndOverlaysService games,HardwareAndTvService hw,
        TvSeriesService series,CollectionsAndMusicDlService music,MusicAndQobuzService ost,GameMetricsOverlayService metrics,
        InputTuningService input,UniversalGameUpdaterService updates,DlcAndIntegrityService dlc,CancellationToken ct,PerformanceDriversService? perf=null)
    {
        static object Error(string message)=>new {ok=false,message};
        if(r.Kind is not ("game" or "film" or "music" or "tv") || r.Scope is not ("library" or "title" or "output")
            || r.Goal is not ("auto" or "balanced" or "detail" or "latency" or "quiet" or "night" or "voice" or "clean")
            || r.Action is not ("catalog" or "prepare" or "inspect" or "save" or "undo" or "reset" or "capture" or "play" or "stop" or "update" or "tools" or "sample" or "flicker" or "companions" or "integration-scan" or "addons" or "check-files" or "align" or "review-incident" or "benchmark-dashboard" or "benchmark-label" or "benchmark-review" or "benchmark-start" or "tuning-health" or "memory-target" or "firmware-evidence"))
            return Error("Unknown choice.");
        if (r.Action=="firmware-evidence")
        {
            if(r.Kind!="game")return Error("Choose Games.");
            return await Task.Run(()=>new {ok=true,evidence=FirmwareEvidence.Read()},ct);
        }
        if(r.Action is "tuning-health" or "memory-target")
        {
            if(r.Kind!="game")return Error("Choose Games.");
            if(r.Action=="memory-target" && (!r.Confirmed || string.IsNullOrWhiteSpace(r.KitId) || PcProfileManager.LocalOnly))
                return Error("Confirm the comparison target on this PC first.");
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var memory = r.Action=="memory-target" ? TuningHealth.SetTarget(r.KitId,r.MemoryTargetMt) : TuningHealth.Read();
                if (r.Action=="memory-target" && memory.Ok) perf?.InvalidateOverviewCache();
                var live = metrics.GetLiveSnapshot();
                bool fresh = live.SampledAtTick>0 && Environment.TickCount64-live.SampledAtTick is >=0 and <=2500;
                var tuning = GpuTuningReadback.Read();
                return new {ok=memory.Ok,message=memory.Message,memory,requested=hw.GetCurrentGpuProfile(),tuning,
                    blocked=HardwareAndTvService.TuningBlock(memory,live,Environment.TickCount64),
                    sampledUtc=DateTimeOffset.UtcNow, fresh, sensors=fresh ? new {live.GpuTemp,live.GpuHotSpot,live.GpuMemTemp,
                        live.GpuFanRpm,live.GpuFanPct,live.GpuPower,live.GpuPowerSource,live.GpuUtil,live.GpuVoltageMv,live.TelemetryBackend} : null};
            },ct);
        }
        if(r.Action=="prepare" && r.Kind!="music")return Error("Choose a local music track.");
        if(r.Kind=="music" && r.Action=="inspect" && r.Id=="")
            return new {ok=true,trackPid=_currentMusic?.Launch.Pid??0,session=_currentMusic?.Snapshot()};
        if(r.Action=="companions")return new {ok=true,tool=CompanionSetupService.InstallerReading()};
        if(r.Action=="tools")return new {ok=true,tools=CompanionSetupService.ToolReadings(r.Kind)};
        if(r.Kind=="music" && r.Action=="stop")
        {
            if (_currentMusic?.Launch.Key!=r.Id)return Error("This title is no longer playing.");
            return await MusicControlAsync(new("stop",r.SessionId));
        }
        var library=Library(r.Kind,games,series,music,ost,r.Action is "benchmark-dashboard" or "benchmark-review").Where(x=>!string.IsNullOrEmpty(x.Id)).DistinctBy(x=>x.Id);
        if(r.Action.StartsWith("benchmark-",StringComparison.Ordinal) && r.Kind!="game")return Error("Choose Games.");
        if(r.Action=="benchmark-dashboard")return BenchmarkDashboard(library,metrics,ct);
        if(r.Action=="check-files")
        {
            if(r.Kind=="game")return Error("Use DLC & integrity for games.");
            var checks=library.DistinctBy(x=>x.File,StringComparer.OrdinalIgnoreCase)
                .Select(x=>new {x.Id,reading=InspectMediaSource(x.File,r.Scope=="library",ct)}).ToArray();
            return new {ok=true,checks,checkedAt=DateTime.UtcNow};
        }
        if(r.Action=="integration-scan")return r.Kind=="game"?InspectLibrary(library,ct):Error("Choose Games.");
        var screen=ScreenNow();
        var outputs=Outputs();
        var primary=outputs.FirstOrDefault(o=>o.Primary);
        var hardware=hw.GetHardwareTierProfile();
        var drivers=HardwareAndTvService.DisplayDrivers();
        bool battery=System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus==System.Windows.Forms.PowerLineStatus.Offline;
        string EnvironmentKey(AvScreen active,AvOutput? device)=>Digest(new {schema=3,hardware.GpuName,hardware.CpuName,drivers,screen=active,battery,primary=device?.Id,device?.Hz,device?.Channels});
        string env=EnvironmentKey(screen,primary);
        string RouteKey(AvProfile p)=>r.Kind=="game"?"":EndpointStamp(outputs.FirstOrDefault(o=>p.Route==""?o.Primary:o.Id.Equals(p.Route,StringComparison.OrdinalIgnoreCase)));
        if(r.Action=="catalog")
        {
            var results=ReadEvidence().Where(b=>b.Env==env && b.ProfileConfirmed && !string.IsNullOrEmpty(b.Stamp)).ToLookup(v=>v.Key);
            var items=library.GroupBy(x=>x.File,StringComparer.OrdinalIgnoreCase).Select(group=>{
                var x=group.FirstOrDefault(y=>y.Game?["avPrimary"]?.GetValue<bool>()==true)??group.First();
                var key=AvKey(r.Kind,x.File);
                ExperienceResult? last=null;
                if(results.Contains(key))
                {
                    var rules=ActiveRules(key,screen,outputs);
                    var current=r.Kind=="music" && rules.LocalMp3Fallback && SiblingMp3(x.File) is string alt
                        ? TrackStamp(x.File,alt):r.Kind is "film" or "tv"?VideoStamp(x.File):ContentStamp(x.File);
                    var digest=Digest(rules);
                    var endpoint=RouteKey(rules);
                    last=results[key].FirstOrDefault(b=>b.Stamp==current && b.Plan==digest && b.Endpoint==endpoint);
                }
                return new {x.Id,x.Title,aliases=group.Select(y=>y.Id).ToArray(),leaf=Path.GetFileName(x.File),last=last?.When,passed=last?.Passed};
            }).OrderBy(x=>x.Title).ToArray();
            string? selected=string.IsNullOrWhiteSpace(r.MatchFile)?null:
                library.FirstOrDefault(x=>string.Equals(x.File,r.MatchFile,StringComparison.OrdinalIgnoreCase))?.Id;
            return new {ok=true,items,selected};
        }
        var title=library.FirstOrDefault(x=>x.Id==r.Id);
        if(title==null)return Error("Refresh the library. This entry is no longer available.");
        string file=title.File;
        if(!Path.IsPathFullyQualified(file) || file.StartsWith(@"\\",StringComparison.Ordinal)
            || UniversalPlatformResolver.ShouldSkipSleepingStorage(file) || !File.Exists(file))return Error("Source offline or missing.");
        string key=AvKey(r.Kind,file);
        var game=title.Game;
        bool video=r.Kind is "film" or "tv";
        if(r.Action=="addons")
        {
            if(game==null)return Error("Choose a game.");
            string? root=VerifiedRoot(file,game["dir"]?.ToString())??VerifiedRoot(file,Path.GetDirectoryName(file));
            if(root==null)return Error("No verified local installation folder.");
            var id=game["steamAppId"]?.ToString();
            var info=await dlc.GetComprehensiveGameDlcsAsync(title.Title,id,root,false).WaitAsync(ct);
            var view=JsonSerializer.SerializeToElement(info,UccJson.Web);
            if(!view.TryGetProperty("summary",out var summary))return Error("No add-on data. Check the launcher.");
            string? appMatch=view.GetProperty("steamAppId").GetString();
            return new {ok=true,summary,steamAppId=appMatch,matchedById=view.TryGetProperty("verifiedFolder",out var byFolder) && byFolder.GetBoolean(),
                steam=view.GetProperty("steam").GetProperty("items"),checkedAt=DateTime.UtcNow};
        }
        if(r.Action=="update" && game!=null)
        {
            var check=await updates.CheckSingleGameUpdateAsync(title.Id,false);
            return new {ok=true,check=new {check.CheckedAtIso,check.LatestSource,check.LatestVersion,check.SummaryNote,
                check.OfficialPatchTitle,check.OfficialPatchDate,check.UpdateAvailable,check.UpdateConfidence}};
        }
        var player=video && _currentOffsets?.Key==key?await ReadLiveAsync(file):null;
        if(video && player==null && _currentOffsets?.Key!=key && MatchingProcesses(ProcessRunner.MpvExe).Count>0)
            player=await ReadLiveAsync(file);
        if(player!=null)screen=ActiveVideoScreen(player);
        if(game!=null)
        {
            var running=MatchingProcesses(file);
            if(running.Count==1)screen=ProcessScreen(running.First());
            else foreach(int pid in running)if(AvCapture.Focused([pid])){screen=ProcessScreen(pid);break;}
        }
        env=EnvironmentKey(screen,primary);
        string displayHealth=HardwareAndTvService.DisplayHealth(screen.Hz,drivers);
        bool fault=displayHealth!="ready";
        var incident=game==null?null:GameIncident.For(file);
        if(r.Action is "benchmark-label" or "benchmark-review" or "benchmark-start")
            return BenchmarkAction(r,title,library,metrics,!fault && !screen.Simulated,incident!=null,games,ct);
        if(r.Action=="review-incident")
        {
            if(incident==null || !GameSessionOptimizer.DisplayEligible(screen,true) || MatchingProcesses(file).Count!=0 ||
                !GameIncident.Review(key,r.Revision))return Error("Close this game, verify the graphics driver and refresh the incident.");
            incident=null;
        }
        if(incident!=null && r.Action is "flicker" or "capture")return Error(incident.Observation+" Review this incident before testing.");
        if(fault && r.Kind!="music" && r.Action is "flicker" or "capture")
            return Error("Display driver fault or unknown refresh rate. Check Windows Device Manager before tuning.");
        string stamp=video?VideoStamp(file):ContentStamp(file);
        bool emptyHeader=game==null && EmptyMediaHeader(file);
        string slot=r.Scope=="library"?r.Kind:key;
        string mode=r.Scope=="output"?DisplayScope(screen):"",device=r.Scope=="output"?primary?.Id??"":"";
        if(r.Scope=="output" && device=="")return Error("Connect an audio device first.");
        (AvProfile Policy,string Source,AvPolicyEntry? Local) scoped,actual;
        string revision;
        bool canUndo;
        lock(AvLock)
        {
            string stored=VersionOf(slot,mode,device);
            if(r.Action is "save" or "undo" or "reset")
            {
                if(r.Revision!=Digest(new {stored,env,key,stamp}))return Error("Source, settings or hardware changed. Refresh first.");
                if(r.Action=="save" && (r.Profile?.Valid()!=true ||
                   r.Kind=="music" && r.Profile.MusicEngine=="browser" && DedicatedAudio(r.Profile) ||
                   r.Profile.Route!="" && (r.Scope=="library" || !outputs.Any(o=>o.Id.Equals(r.Profile.Route,StringComparison.OrdinalIgnoreCase)) || WasapiRoute(r.Profile.Route)==null)))
                    return Error("Check profile values and the connected output. A library default must follow Windows.");
                string? error=StoreAv(new(r.Kind,r.Id,mode,device,r.Profile,r.Action,stored),slot,mode,device);
                if(error!=null)return Error(error);
            }
            scoped=ResolveRules(slot,mode,device);
            actual=ResolveRules(key,DisplayScope(screen),primary?.Id??"");
            canUndo=scoped.Local!=null || ReadRules().Removed.ContainsKey(Slot(slot,mode,device));
            revision=Digest(new {stored=VersionOf(slot,mode,device),env,key,stamp});
        }
        if(r.Action is "capture" or "flicker" or "align" or "play" or "prepare" && r.Revision!="" && r.Revision!=revision)
            return Error("Your file, hardware or settings changed. Refresh before starting.");
        if(r.Action=="flicker")
        {
            if(game==null || r.Seconds is <3 or >10 || r.Wait is <0 or >600 || r.Threshold is <5 or >220)
                return Error("Choose a game and check the sample limits.");
            long deadline=Environment.TickCount64+r.Wait*1000L;
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                var ids=MatchingProcesses(file);
                if(AvCapture.Current(ids) is {} binding)
                {
                    var selected=binding.Screen;
                    if(r.Scope=="output" && selected.Identity!=screen.Identity)
                        return Error("The game is on a different display. Review its output profile before sampling.");
                    var endpoint=Outputs().FirstOrDefault(o=>o.Primary);
                    string original=VersionOf(slot,mode,device);
                    if(Digest(new {stored=original,env,key,stamp})!=revision || EndpointStamp(endpoint)!=EndpointStamp(primary))
                        return Error("Settings or output changed while waiting. Refresh first.");
                    string context=EnvironmentKey(selected,endpoint);
                    string activeVersion=VersionOf(key,selected.Identity,endpoint?.Id??"");
                    string resultVersion=Digest(new {stored=original,env=context,key,stamp});
                    bool Current()=>ContentStamp(file)==stamp &&
                        VersionOf(slot,mode,device)==original && VersionOf(key,selected.Identity,endpoint?.Id??"")==activeVersion &&
                        EndpointStamp(Outputs().FirstOrDefault(o=>o.Primary))==EndpointStamp(endpoint);
                    return await AvCapture.SampleAsync([binding.Pid],new("game",r.Id,Seconds:r.Seconds,Threshold:r.Threshold),
                        ct,selected,Current,resultVersion,context,stamp);
                }
                if(Environment.TickCount64>=deadline)return Error("No matching foreground game.");
                await Task.Delay(500,ct);
            }
        }
        var profile=actual.Policy;
        string? fallback=emptyHeader && r.Kind=="music"?await DecodedAlternativeAsync(file,profile):null;
        if(emptyHeader && fallback==null && r.Action is "capture" or "play" or "prepare")
            return Error("Empty media header. Check download progress or restore a verified copy.");
        string audioFile=fallback??file;
        if (r.Action=="prepare" && r.Kind=="music" && !string.IsNullOrEmpty(r.MatchFile))
        {
            var (stem,_)=music.ResolveSafeAudioFileStream(r.MatchFile);
            if(stem==null || !SameAbsoluteFile(stem,Path.ChangeExtension(file,"instrumental.mp3")) || EmptyMediaHeader(stem))
                return Error("The matching instrumental stem is missing or unreadable.");
            audioFile=stem;
        }
        if(audioFile!=file)stamp=TrackStamp(file,audioFile);
        var playing=r.Kind=="music"?PlayingTrack(key):null;
        bool needsRestart=playing!=null && (playing.Stamp!=stamp || playing.Settings!=profile || playing.Env!=env || playing.Source!=audioFile);
        if(needsRestart && r.Action=="capture")return Error("Settings, source or hardware changed. Stop the track and replay before measuring.");
        var history=ReadEvidence().Where(x=>x.Key==key).Take(20).ToArray();
        if(r.Action=="capture")return await CaptureExperience(r,metrics,key,file,env,stamp,profile,screen,primary,EnvironmentKey,ct);
        if(r.Action is "play" or "prepare")
        {
            if(r.Kind!="music" || Path.GetExtension(file).ToLowerInvariant() is not (".flac" or ".mp3" or ".aac" or ".wav" or ".ogg" or ".opus" or ".m4a" or ".alac" or ".wma" or ".aiff"))
                return Error("Use the library player for this file.");
            if(profile.Route!="" && !outputs.Any(o=>o.Id.Equals(profile.Route,StringComparison.OrdinalIgnoreCase)))return Error("Selected output is offline.");
            var (sessionId,error)=await PrepareMusicAsync(key,audioFile,profile,file,env,stamp,title.Title,r.VolumePct,r.Action=="play",ct);
            if(error!=null)return Error(error);
            if(r.Action=="prepare")return new {ok=true,sessionId,key,alternative=Path.GetFileName(fallback)};
        }
        bool legacy=GameSessionOptimizer.IsLegacy(game);
        bool competitive=GameSessionOptimizer.IsCompetitive(game);
        var recommendation=game!=null && fault?scoped.Policy:Recommend(r.Kind,r.Goal,scoped.Policy,hardware,screen,competitive,legacy,battery);
        var media=video?await ProbeAvAsync(file,r.Action=="sample"):null;
        var snap=metrics.GetLiveSnapshot();
        bool gameLive=game!=null && snap.IsGameActive && MatchingProcesses(file).Contains(snap.ActiveProcessId);
        var sidecar=video?ProfileSidecar(file,profile):null;
        if(r.Action=="align" && (media==null || sidecar==null))return Error("Select video with a matching SRT in your preferred language.");
        var timing=sidecar!=null && r.Action=="align" && media!=null?
            await MeasureSidecarAsync(file,media,sidecar,key):sidecar!=null?KnownTiming(key,file,sidecar):null;
        string[] playbackIssues=player==null?[]:VideoIssues(player,key,stamp,profile,screen);
        if(video && playbackIssues.Length!=0)needsRestart=true;
        int trackPid=r.Kind=="music"?MusicPid(key):0;
        var routed=outputs.FirstOrDefault(o=>o.Id.Equals(profile.Route,StringComparison.OrdinalIgnoreCase))??primary;
        var session=game==null?null:GameSessionOptimizer.BuildForTarget(fault?profile with {Session="off"}:PowerPolicy(profile,battery),screen,competitive,
            GameSessionOptimizer.IsUnity(file),GameSessionOptimizer.Allowed(title.Title,file),game["avHookOverride"]?.GetValue<bool>()==false,legacy,title.Title,GameSessionOptimizer.SharedConflict(game));
        var match=GameSessionOptimizer.Last;
        return new {ok=true,key,title.Title,leaf=Path.GetFileName(file),hardware,screen,drivers,fault,displayHealth,outputs,battery,env,revision,
            stamp,incident,emptyHeader,alternative=Path.GetFileName(fallback),needsRestart,canUndo,endpoint=RouteKey(profile),storage=new {profiles=_rulesRecovery,history=_historyRecovery},
            profile=scoped.Policy,local=scoped.Local!=null,source=scoped.Source,effective=profile,effectiveSource=actual.Source,
            recommendation,history,competitive,legacy,session,gameLive,player,trackPid,routed,musicSession=_currentMusic?.Snapshot(),
            lastRun=game==null?null:metrics.LastRun(file),
            launchDisplay=game==null?null:games.PreviewDisplay(game,screen,fault?profile with {Session="off"}:PowerPolicy(profile,battery)),
            activePlan=Digest(profile),peripherals=input.ReadCurrent(),gameInfo=game==null?null:new {
                watcher=NativeAutomationWatchersService.SessionPolicyState(),
                frameLimit=GameCapProfiles.Preview(file,session!,screen,legacy),origins=game["avOrigins"],conflict=game["avConflict"],engine=game["engine"],api=game["api"],hdr=game["hdrStatus"],injections=game["avEvidence"],
                database=GameOptimizationEngineService.FindOptimizedProfile(title.Title),reading=match?.Key==key?match:null,
                snap.HwInfoConnected,snap.RtssConnected,live=gameLive?new {snap.LiveFps,snap.P99Ms,snap.Low1Fps,snap.GpuTemp,snap.GpuPower}:null,
                inspection=InspectIntegration(file,game["dir"]?.ToString())},
            playbackIssues,timing,defaultPlayer=video?LoadCinemaUserState().CinemaPlayer:null,sidecar=Path.GetFileName(sidecar),media,signal=media==null?null:ResolveSignal(media,profile),
            mpv=media==null?null:AvOptions(media,screen,profile,timing,sidecar!=null && profile.Captions!="off"),
            filter=AudioFilter(profile.Dynamics),track=r.Kind=="music" && (!emptyHeader||fallback!=null)?await AudioMetadata(audioFile):null};
    }
}
