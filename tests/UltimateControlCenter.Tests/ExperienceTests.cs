using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class ExperienceTests
{
    [Fact]
    public void SeparatesGradualChangesFromBrightnessReversals()
    {
        Assert.Equal(0,AvCapture.Reversals([1,50,100,150,200,245],35));
        Assert.Equal(0,AvCapture.Reversals([80,81,80,81,80],35));
        Assert.Equal(3,AvCapture.Reversals([10,80,15,120,5],35));
    }
    private static HardwareTierProfile Hardware(int hz,int ram=12,bool discrete=true) =>
        new("Test adapter","Test",ram,discrete,"Test","Auto","Auto","Test CPU",8,2560,1440,hz,hz,0,0,false);

    [Theory]
    [InlineData(60,57)]
    [InlineData(120,116)]
    [InlineData(144,138)]
    [InlineData(165,158)]
    [InlineData(240,230)]
    [InlineData(480,460)]
    public void RebuildsTargetsOnThisDisplay(int hz,int expected)
    {
        var screen=new AvScreen("desktop",hz,0,false,2560,1440);
        var plan=CinemaAndSystemService.Recommend("game","auto",new(),Hardware(hz),screen,true,false,false);
        Assert.Equal(0,plan.TargetFps);
        Assert.Equal("auto",plan.Session);
        var launch=GameSessionOptimizer.Build(plan,screen,true,false,true,false,false);
        Assert.Equal(expected,launch.TargetFps);
        Assert.Equal("responsive",launch.Strategy);
        var moved=GameSessionOptimizer.Build(plan,screen with {Hz=60},false,false,true,false,false);
        Assert.Equal(57,moved.TargetFps);
        Assert.Equal("balanced",moved.Strategy);
        Assert.Equal(0,GameSessionOptimizer.Build(plan,screen,false,false,true,false,true).TargetFps);
        Assert.False(plan.PaceSession);
        Assert.True(plan.Valid());
        Assert.False(plan.SyncHdr);
    }
    [Theory]
    [InlineData(4,false,"quality","balanced")]
    [InlineData(16,true,"native","quality")]
    public void RespectsVramAndIntegratedAdapters(int ram,bool discrete,string upscale,string quality)
    {
        var plan=CinemaAndSystemService.Recommend("game","detail",new(),Hardware(144,ram,discrete),new("desk",144,900,true,3840,2160),false,false,false);
        Assert.Equal(upscale,plan.Upscale);
        Assert.Equal(quality,plan.Quality);
        Assert.True(plan.SyncHdr);
    }
    [Fact]
    public void PreservesLegacyTimingAndHonoursPowerChoice()
    {
        var plan=CinemaAndSystemService.Recommend("game","auto",new(),Hardware(120),new("desk",120,0,false),false,true,false);
        Assert.Equal(0,plan.TargetFps);
        Assert.Equal("inherit",plan.Upscale);
        Assert.Equal("auto",plan.Session);
        Assert.Equal("off",CinemaAndSystemService.PowerPolicy(plan,true).Session);
        Assert.Equal(plan,CinemaAndSystemService.PowerPolicy(plan,false));
        Assert.Equal("auto",CinemaAndSystemService.PowerPolicy(plan with {ConserveBattery=false},true).Session);
    }
    [Theory]
    [InlineData("music")]
    [InlineData("film")]
    [InlineData("tv")]
    public void FidelityDefaultsRetainTimingAndAvoidStaleRoutes(string kind)
    {
        var p=new AvProfile {Saturation=18,DelayMs=480,Route="old-device",Dynamics="voice",Captions="de"};
        var plan=CinemaAndSystemService.Recommend(kind,"auto",p,Hardware(60),new("desk",60,0,null),false,false,false);
        Assert.Equal(480,plan.DelayMs);
        Assert.Equal("de",plan.Captions);
        Assert.Equal("",plan.Route);
        Assert.Equal(0,plan.Saturation);
        Assert.Equal("no",plan.Banding);
        Assert.Null(CinemaAndSystemService.AudioFilter(plan.Dynamics));
        Assert.Equal("voice",p.Dynamics);
        Assert.True(plan.Valid());
        Assert.False((plan with {Dynamics="unknown"}).Valid());
        Assert.False((plan with {Captions="invalid"}).Valid());
    }
    [Theory]
    [InlineData("night")]
    [InlineData("voice")]
    public void AudioSuggestionsPreservePresentationAndRouting(string mode)
    {
        var p=new AvProfile {Presentation="software",Picture="sdr",Layout="stereo",Route="Headset",DelayMs=300};
        var plan=CinemaAndSystemService.Recommend("film",mode,p,Hardware(60),new("desk",60,0,null),false,false,false);
        Assert.Equal(p with {Dynamics=mode},plan);
    }
    [Fact]
    public void UnknownDisplayPeakDoesNotInheritAnUnverifiedLuminance()
    {
        var media=new AvMedia(3840,2160,"smpte2084","bt2020","yuv420p10le","progressive",false,"24/1",[],[],"metadata");
        var screen=new AvScreen("desk",120,1300,true,3840,2160,false);
        var options=CinemaAndSystemService.AvOptions(media,screen,new(),null,false);
        Assert.Equal("auto",options["target-peak"]);
        Assert.Equal("pq",options["target-trc"]);
        Assert.Equal("600",CinemaAndSystemService.AvOptions(media,screen,new(){Peak=600},null,false)["target-peak"]);
    }
    [Fact]
    public void IntegrationInspectionIsLocalReadOnlyAndNeverReturnsValues()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(root.FullName,"cream_api.ini");
            const string sample="[section]\nprivateValue=do-not-emit";
            File.WriteAllText(path,sample);
            var view=JsonSerializer.SerializeToElement(CinemaAndSystemService.InspectIntegration(Path.Combine(root.FullName,"game.exe"),root.FullName));
            Assert.True(view.GetProperty("detected").GetBoolean());
            Assert.Equal(1,view.GetProperty("artifacts").GetArrayLength());
            Assert.DoesNotContain("do-not-emit",view.GetRawText());
            Assert.Equal(sample,File.ReadAllText(path));
        }
        finally{root.Delete(true);}
    }

    [Fact]
    public void FreshOrOlderProfilesRequireOptInForPersistentActions()
    {
        foreach(string json in new[]{"{}", """{"friendPcOsMutationsApproved":true,"autoOptimizeNewGamesOnScan":true,"autoAudioHijackGuardOnHotplug":true,"preLaunchDllAndEngineHealer":true}"""})
        {
            var cfg=JsonSerializer.Deserialize<UniversalAutoOptimizerConfig>(json,UccJson.Web)!;
            cfg.MigrateChoices();
            Assert.True(cfg.Enabled);
            Assert.False(cfg.FriendPcOsMutationsApproved);
            Assert.False(cfg.AutoOptimizeNewGamesOnScan);
            Assert.False(cfg.PreLaunchDllAndEngineHealer);
            Assert.False(cfg.AutoAudioHijackGuardOnHotplug);
            cfg.FriendPcOsMutationsApproved=true;
            cfg.MigrateChoices();
            Assert.True(cfg.FriendPcOsMutationsApproved);
        }
        var watcher=new EqCinemaWatcherConfig{LockGpuTuned24x7=true,LockMaxPerformancePowerPlan=true,AutoRtssDisplaySync=true};
        NativeAutomationWatchersService.MigrateWatcherChoices(watcher);
        Assert.True(watcher.BoostActiveGameCpuAndTimer);
        Assert.False(watcher.LockGpuTuned24x7);
        Assert.False(watcher.LockMaxPerformancePowerPlan);
        Assert.False(watcher.AutoRtssDisplaySync);
        watcher.AutoRtssDisplaySync=true;
        NativeAutomationWatchersService.MigrateWatcherChoices(watcher);
        Assert.True(watcher.AutoRtssDisplaySync);
        Assert.False(new PartyConfigState().P2pServerEnabled);
        Assert.False(new Wave7StudioConfig().AutoSyncLudusaviConfig);
    }

    [Fact]
    public void AnUpdateNeedsTheExactReviewedInstallation()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string target=Path.Combine(root.FullName,"test.exe");
            File.WriteAllText(target,"one");
            string id=UniversalGameUpdaterService.TargetIdentity(root.FullName,target);
            var prior=CinemaAndSystemService.ContentStamp(target);
            Assert.NotEmpty(id);
            Assert.True(UniversalGameUpdaterService.MatchesReview(id,id));
            Assert.False(UniversalGameUpdaterService.MatchesReview(id,null));
            Assert.False(UniversalGameUpdaterService.MatchesReview("",""));
            File.WriteAllText(target,"changed build");
            Assert.NotEqual(prior,CinemaAndSystemService.ContentStamp(target));
            Assert.False(UniversalGameUpdaterService.MatchesReview(UniversalGameUpdaterService.TargetIdentity(root.FullName,target),id));
            Assert.Empty(UniversalGameUpdaterService.TargetIdentity(Path.Combine(root.FullName,"other"),target));
        }
        finally{root.Delete(true);}
    }

    [Theory]
    [InlineData(2,0,"120",true,true)]
    [InlineData(2,0,"100",false,true)]
    [InlineData(4,700,"100",false,true)]
    [InlineData(4,0,"0",false,false)]
    public void SeparatesManifestHintsFromQueue(int flags,long bytes,string target,bool queued,bool review)
    {
        var app=new SteamAppStats("1","test","","",1,flags,0,bytes,0,0,"",false,[],"100",target);
        Assert.Equal(queued,app.Queued);
        Assert.Equal(review,app.CheckLauncher);
    }

    [Fact]
    public void FailsClosedWithAnUnreadableEvidenceStore()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(root.FullName,"history.json");
            foreach(string corrupt in new[]{"[","",new string('\0',32),"""{"unexpected":1}"""})
            {
                File.WriteAllText(path,corrupt);
                var value=CinemaAndSystemService.ReadVerified<int[]>(path,a=>a.Length>0,()=>[],out var status);
                Assert.Empty(value);
                Assert.Equal("unavailable",status);
                Assert.Equal(corrupt,File.ReadAllText(path));
            }
            File.WriteAllText(path,"[");
            File.WriteAllText(path+".prev","[7]");
            var safe=CinemaAndSystemService.ReadVerified<int[]>(path,a=>a.Length>0,()=>[],out var state);
            Assert.Equal(7,Assert.Single(safe));
            Assert.Equal("recovered",state);
            Assert.Equal("[7]",File.ReadAllText(path));
        }
        finally{root.Delete(true);}
    }

    [Theory]
    [InlineData(".flac")]
    [InlineData(".wav")]
    [InlineData(".mp4")]
    [InlineData(".mkv")]
    public void HeaderAndRegionSamplingNeverMutateSources(string ext)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string file=Path.Combine(root.FullName,"track"+ext);
            var data=new byte[512*1024];
            File.WriteAllBytes(file,data);
            Assert.True(CinemaAndSystemService.EmptyMediaHeader(file));
            var header=CinemaAndSystemService.InspectMediaSource(file,false,CancellationToken.None);
            Assert.Equal("empty header",header.State);
            data[0]=42;
            File.WriteAllBytes(file,data);
            Assert.False(CinemaAndSystemService.EmptyMediaHeader(file));
            var result=CinemaAndSystemService.InspectMediaSource(file,true,CancellationToken.None);
            Assert.Equal("empty regions",result.State);
            Assert.True(result.Checked>5);
            Assert.Equal(data,File.ReadAllBytes(file));
            Assert.Throws<OperationCanceledException>(()=>CinemaAndSystemService.InspectMediaSource(file,true,new(true)));
        }
        finally{root.Delete(true);}
    }

    [Fact]
    public void ReadbackReportsOnlySettingsThatChanged()
    {
        Assert.Empty(InputTuningService.Mismatches(new(),new()));
        var fields=InputTuningService.Mismatches(new(){MouseSpeed=18},new());
        Assert.Equal(nameof(InputSettingsSnapshot.MouseSpeed),Assert.Single(fields));
    }

    [Fact]
    public void DifferentPanelsDoNotShareTheSameOutputSlot()
    {
        var a=new AvScreen("4K240",144,900,true,2560,1440,false,"panel-a");
        Assert.NotEqual(CinemaAndSystemService.DisplayScope(a),CinemaAndSystemService.DisplayScope(a with {Panel="panel-b"}));
        Assert.NotEqual(CinemaAndSystemService.DisplayScope(a),CinemaAndSystemService.DisplayScope(a with {Hz=120}));
        Assert.NotEqual(a.Mode,CinemaAndSystemService.DisplayScope(a with {Panel=""}));
        Assert.NotEqual(a.Identity,(a with {Hdr=false}).Identity);
        Assert.NotEqual((a with {Panel=""}).Identity,(a with {Panel="",WindowsId="preview"}).Identity);
        Assert.NotEqual((a with {Panel=""}).Identity,(a with {Panel="",Hdr=false}).Identity);
    }

    [Fact]
    public void RestoreOnlyOurVerifiedTemporaryDeviceFormat()
    {
        var original = new AudioAndMicService.EndpointPcm(6, 32, 24, 96000, 0x3f, true);
        var lease = new AudioAndMicService.TemporaryFormat("headset",original);
        Assert.True(original.Supported);
        Assert.False((original with {Mask=0x3}).Supported);
        Assert.False((original with {Valid=12}).Supported);
        Assert.False((original with {Bits=16}).Supported);
        Assert.False((original with {Extensible=false}).Supported);
        Assert.True(lease.CanRestore("headset",original.Compatible));
        Assert.False(lease.CanRestore("unplugged",original.Compatible));
        Assert.False(lease.CanRestore("headset",original));
        Assert.False(lease.CanRestore("headset",original.Compatible with {Rate=44100}));
        Assert.False(lease.CanRestore("headset",null));
        Assert.Equal(6,original.Compatible.Channels);
        Assert.Equal(0x3fu,original.Compatible.Mask);
    }

    [Fact]
    public void AviSpotsZeroedIndexEntriesWithoutTreatingSilenceAsDamage()
    {
        var file = new byte[8192+20];
        "RIFF"u8.CopyTo(file);
        BitConverter.GetBytes(file.Length-8).CopyTo(file,4);
        "AVI idx1"u8.CopyTo(file.AsSpan(8));
        BitConverter.GetBytes(8192).CopyTo(file,16);
        using var stream = new MemoryStream(file);
        Assert.Equal("empty AVI index",MediaIndex.Check(stream,file,default));
        file[20]=1;
        file[4116]=1;
        Assert.Null(MediaIndex.Check(stream,file,default));
        BitConverter.GetBytes(int.MaxValue).CopyTo(file,16);
        Assert.Null(MediaIndex.Check(stream,file,default));
        "WAVE"u8.CopyTo(file.AsSpan(8));
        Assert.Null(MediaIndex.Check(stream,file,default));
    }

    [Fact]
    public void MatroskaExaminesOnlyTheAdvertisedCuePosition()
    {
        byte[] head = [0x1a,0x45,0xdf,0xa3,0x80, 0x18,0x53,0x80,0x67,0xff,
            0x11,0x4d,0x9b,0x74,0x8e, 0x4d,0xbb,0x8b,
            0x53,0xab,0x84,0x1c,0x53,0xbb,0x6b, 0x53,0xac,0x81,100];
        byte[] bytes = new byte[256];
        head.CopyTo(bytes,0);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(110L, MediaIndex.CuePosition(head,stream.Length));
        Assert.Equal("empty Matroska cues",MediaIndex.Check(stream,head,default));
        bytes[110]=0x1c;
        Assert.Null(MediaIndex.Check(stream,head,default));
        for (int i=0;i<head.Length;i++) Assert.Null(MediaIndex.CuePosition(head.AsSpan(0,i),256));
        head[^1]=255;
        Assert.Null(MediaIndex.CuePosition(head,256));
    }

    [Theory]
    [InlineData(true,3840,2160,120,"TV120")]
    [InlineData(true,3840,2160,60,"TV")]
    [InlineData(false,3840,2160,240,"4K240")]
    [InlineData(false,1920,1080,480,"FHD480")]
    [InlineData(false,1920,1080,60,"Monitor")]
    [InlineData(false,2560,1440,480,"Monitor")]
    public void ActualDimensionsDrivePanelLabels(bool tv,int width,int height,int hz,string mode) =>
        Assert.Equal(mode,CinemaAndSystemService.PanelMode(tv,width,height,hz));

    [Fact]
    public void UnavailableDriverOrFallbackSuspendsAutomaticTuning()
    {
        HardwareAndTvService.AdapterState ok=new("GPU","31.0",0);
        Assert.Equal("ready",HardwareAndTvService.DisplayHealth(144,[ok]));
        Assert.Equal("ready",HardwareAndTvService.DisplayHealth(144,[ok,ok with{Code=22}]));
        Assert.Equal("driver fault",HardwareAndTvService.DisplayHealth(144,[ok,ok with{Code=43}]));
        Assert.NotEqual("ready",HardwareAndTvService.DisplayHealth(144,[]));
        Assert.NotEqual("ready",HardwareAndTvService.DisplayHealth(144,[ok with{Code=-1}]));
        Assert.NotEqual("ready",HardwareAndTvService.DisplayHealth(144,[ok with{Code=22}]));
        Assert.NotEqual("ready",HardwareAndTvService.DisplayHealth(144,[ok with{Name="Microsoft Basic Display Adapter"}]));
        Assert.NotEqual("ready",HardwareAndTvService.DisplayHealth(0,[ok]));
        Assert.False(NativeDisplaySwitchHelper.IsHdrMode(1));
        Assert.True(NativeDisplaySwitchHelper.IsHdrMode(2));
        Assert.Null(NativeDisplaySwitchHelper.IsHdrMode(19));
    }

    [Fact]
    public void MusicProofRequiresExpectedFilterIdentity()
    {
        var noFilters=JsonSerializer.SerializeToElement(Array.Empty<object>());
        var filter=JsonSerializer.SerializeToElement(new[]{new {label="ucc-audio",enabled=true,@params=new {graph="acompressor=threshold=0.125:ratio=4:attack=15:release=250"}}});
        Assert.True(CinemaAndSystemService.MusicFiltersMatch(noFilters,"original"));
        Assert.False(CinemaAndSystemService.MusicFiltersMatch(noFilters,"night"));
        Assert.True(CinemaAndSystemService.MusicFiltersMatch(filter,"night"));
        Assert.False(CinemaAndSystemService.MusicFiltersMatch(filter,"voice"));
        Assert.False(CinemaAndSystemService.MusicFiltersMatch(filter,"original"));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PeriodicCuesDoNotEarnAutomaticCorrection(bool shifted)
    {
        long[] cues=[.. Enumerable.Range(0,120).Select(i=>3000L*i)];
        var match=CinemaTiming.Measure(cues,cues.Select((c,i)=>c+(shifted && i%40>=24?1700L:1100L)));
        Assert.False(match.Reliable);
    }

    [Fact]
    public void VoiceAndWatcherDefaultsLeaveLoginAndHostingAlone()
    {
        var phone=new MobileRemoteAndVoiceConfig();
        Assert.False(phone.RemoteChosen);
        Assert.False(phone.RemoteEnabled);
        var next=NativeAutomationWatchersService.WatcherDefaultsKeepingSignIn(new()
            {AutoStartOnLogin=false,LoginFallback=true,AutoStartDefaultApplied=true,StartInTray=true});
        Assert.False(next.AutoStartOnLogin);
        Assert.True(next.StartInTray && next.LoginFallback && next.AutoStartDefaultApplied);
    }

    [Fact]
    public void MeasurementDetectsPartialAndChangedFilters()
    {
        var wrong=JsonSerializer.SerializeToElement(new[]{new {label="ucc-audio",enabled=true,@params=new {graph="acompressor=threshold=0.125"}}});
        Assert.False(CinemaAndSystemService.MusicFiltersMatch(wrong,"night"));
        var props=new Dictionary<string,JsonElement>{
            ["glsl-shaders"]=JsonSerializer.SerializeToElement(new[]{"~~/shaders/A.glsl","~~/shaders/B.glsl"}),
            ["volume"]=JsonSerializer.SerializeToElement(10),["mute"]=JsonSerializer.SerializeToElement(false)};
        Assert.True(CinemaAndSystemService.ShaderMatch(props,"~~/shaders/A.glsl;~~/shaders/B.glsl"));
        Assert.False(CinemaAndSystemService.ShaderMatch(props,"~~/shaders/B.glsl"));
        Assert.True(CinemaAndSystemService.ActiveAudio(props));
        props["mute"]=JsonSerializer.SerializeToElement(true);
        Assert.False(CinemaAndSystemService.ActiveAudio(props));
    }


    [Fact]
    public void FramesAreCountedOnceForEachRtssInterval()
    {
        var meter=new FrameTrial();
        meter.Arm(true);
        var first=meter.Observe(123,"RTSS",5000,4000,5000,60,[10]);
        var old=meter.Observe(123,"RTSS",5250,4000,5000,60,[15,22]);
        Assert.Equal(first,old);
        var second=meter.Observe(123,"RTSS",6000,5000,6000,480,[]);
        Assert.True(FrameTrial.Measure(first,second,out long n,out double sec,out double fps));
        Assert.Equal(480,n);
        Assert.Equal(1,sec);
        Assert.Equal(480,fps);
        var missing=meter.Observe(123,"RTSS",8000,7000,8000,80,[]);
        Assert.False(FrameTrial.Measure(second,missing,out _,out _,out _));
        meter.Arm(false);
        Assert.False(meter.Current(missing));
    }

    [Fact]
    public void PresentMonRejectsInvalidRowsAndUsesTimeWeightedThroughput()
    {
        Assert.True(FrameTrial.ParseFrame(["112","10.25"],0,1,112,out _));
        Assert.False(FrameTrial.ParseFrame(["113","10.25"],0,1,112,out _));
        Assert.False(FrameTrial.ParseFrame(["112","NaN"],0,1,112,out _));
        Assert.False(FrameTrial.ParseFrame(["112","10.25"],-1,1,112,out _));
        var meter=new FrameTrial();
        meter.Arm(true);
        var begin=meter.Observe(112,"PresentMon",10000,0,0,0,[10]);
        meter.Observe(112,"PresentMon",11500,0,0,0,Enumerable.Repeat(1000d/30,45).ToList());
        var end=meter.Observe(112,"PresentMon",12000,0,0,0,Enumerable.Repeat(1000d/120,60).ToList());
        Assert.True(FrameTrial.Measure(begin,end,out long frames,out _,out double average));
        Assert.Equal(52.5,average,3);
        Assert.Equal(105,frames);
        Assert.Equal(33.33,meter.Percentile(begin,end));
        Assert.Equal(end,meter.Observe(112,"PresentMon",12200,0,0,0,[]));
        meter.Observe(0,"",12300,0,0,0,[]);
        Assert.False(meter.Current(end));
    }

    [Fact]
    public void TimingPercentilesUseTheNearestRank()
    {
        double[] frames=[..Enumerable.Repeat(10d,98),100d];
        Assert.Equal(100,GameMetricsOverlayService.ComputePercentilesMs(frames).p99);
    }

    [Fact]
    public void ProfileRecoveryPreservesTruncatedBytesAndReadsValidBackup()
    {
        var dir=Directory.CreateTempSubdirectory("ucc-read-profile-");
        try
        {
            string path=Path.Combine(dir.FullName,"profile.json");
            Assert.Equal("new",PcProfileManager.LoadProfileFile(path).State);
            File.WriteAllText(path,"{\"FilmRoots\":");
            Assert.Equal("unreadable",PcProfileManager.LoadProfileFile(path).State);
            File.WriteAllText(path+".prev",JsonSerializer.Serialize(new PcProfile{FilmRoots=["films-a"]}));
            var recovered=PcProfileManager.LoadProfileFile(path);
            Assert.Equal("backup",recovered.State);
            Assert.Equal("films-a",Assert.Single(recovered.Content!.FilmRoots));
            Assert.Equal("{\"FilmRoots\":",File.ReadAllText(path));
            File.WriteAllText(path,"{\"FilmRoots\":null}");
            Assert.Equal("backup",PcProfileManager.LoadProfileFile(path).State);
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public void UnscopedIsolatedLaunchUsesTempFolder()
    {
        string path=PcProfileManager.ResolveGameToolsRoot(null,true);
        Assert.StartsWith(Path.GetTempPath(),path,StringComparison.OrdinalIgnoreCase);
        Assert.Equal(path,PcProfileManager.ResolveGameToolsRoot(null,true));
    }


    [Fact]
    public void ReviewedTwoWayPatchRejectsDriftAndRestoresEveryByte()
    {
        var temp = Directory.CreateTempSubdirectory("ucc-patch-review-");
        try
        {
            string target = temp.CreateSubdirectory("game").FullName, source = temp.CreateSubdirectory("patch").FullName;
            string file = Path.Combine(target, "example.bin"), extra = Path.Combine(target, "extra.bin");
            string saved = Path.Combine(target, "progress.sav");
            File.WriteAllText(file, "old"); File.WriteAllText(saved, "user");
            File.WriteAllText(Path.Combine(source, "example.bin"), "new");
            File.WriteAllText(Path.Combine(source, "extra.bin"), "added");
            File.WriteAllText(Path.Combine(source, "progress.sav"), "empty");
            var review = ReviewedFiles.Plan(target, source, "", "game-installer-1", (_, _, _) => false);
            Assert.Equal(2, review.Changes.Count);
            Assert.Single(review.Kept);
            string backup = Path.Combine(temp.FullName, "backup");
            Assert.Throws<InvalidOperationException>(() => ReviewedFiles.Commit(review, "changed", backup));
            File.WriteAllText(file, "edit");
            Assert.Throws<IOException>(() => ReviewedFiles.Commit(review, review.Stamp, backup));
            Assert.False(File.Exists(extra));
            File.WriteAllText(file, "old");
            ReviewedFiles.Commit(review, review.Stamp, backup);
            Assert.Equal("new", File.ReadAllText(file));
            Assert.Equal("user", File.ReadAllText(saved));
            var final = ReviewedFiles.Load(backup, target, review.Stamp);
            var inverse = ReviewedFiles.Reverse(final, backup);
            string undo = Path.Combine(temp.FullName, "undo");
            File.WriteAllText(saved, "new save");
            File.WriteAllText(extra, "player changed");
            Assert.Single(ReviewedFiles.Conflicts(inverse));
            Assert.Throws<IOException>(() => ReviewedFiles.Commit(inverse, inverse.Stamp, undo));
            Assert.Equal("new", File.ReadAllText(file));
            Assert.Equal("player changed", File.ReadAllText(extra));
            File.WriteAllText(extra, "added");
            ReviewedFiles.Commit(inverse, inverse.Stamp, undo);
            Assert.Equal("old", File.ReadAllText(file));
            Assert.Equal("new save", File.ReadAllText(saved));
            Assert.False(File.Exists(extra));
            Assert.NotEmpty(ReviewedFiles.Conflicts(inverse));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void InvalidPatchOrBackupCannotModifyFiles()
    {
        var temp = Directory.CreateTempSubdirectory("ucc-patch-invalid-");
        try
        {
            string target = temp.CreateSubdirectory("game").FullName, source = temp.CreateSubdirectory("patch").FullName;
            var empty = ReviewedFiles.Plan(target, source, "", "game", (_, _, _) => false);
            string backup = Path.Combine(temp.FullName, "backup");
            Assert.Throws<InvalidOperationException>(() => ReviewedFiles.Commit(empty, empty.Stamp, backup));
            Assert.Throws<InvalidDataException>(() => ReviewedFiles.Below(target, "../outside"));
            File.WriteAllText(Path.Combine(source, "game.bin"), "data");
            File.WriteAllText(Path.Combine(target, "game.bin"), "old");
            var review = ReviewedFiles.Plan(target, source, "", "game", (_, _, _) => false);
            File.WriteAllText(Path.Combine(source, "game.bin"), "tampered");
            Assert.Throws<IOException>(() => ReviewedFiles.Commit(review, review.Stamp, backup));
            File.WriteAllText(Path.Combine(source, "game.bin"), "data");
            ReviewedFiles.Commit(review, review.Stamp, backup);
            var reverse = ReviewedFiles.Reverse(review, backup);
            File.WriteAllText(reverse.Changes[0].Source, "corrupt");
            Assert.Single(ReviewedFiles.Conflicts(reverse));
            File.WriteAllText(Path.Combine(backup, "complete.json"), "\"other\"");
            Assert.Throws<InvalidDataException>(() => ReviewedFiles.Load(backup, target, review.Stamp));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void InstallerExitProvesOnlyExit()
    {
        Assert.Equal("Canceled", UniversalGameUpdaterService.InstallerOutcome(1602));
        Assert.Equal("Canceled", UniversalGameUpdaterService.InstallerOutcome(1223));
        Assert.Equal("ExitedUnverified", UniversalGameUpdaterService.InstallerOutcome(0));
        Assert.Equal("Error", UniversalGameUpdaterService.InstallerOutcome(1));
        Assert.Equal("Unknown", UniversalGameUpdaterService.InstallerOutcome(null));
    }

    [Fact]
    public void MatchStoreByProductAndFolderAndIgnoreSchemaVersion()
    {
        var temp = Directory.CreateTempSubdirectory("ucc-test-localbuild-");
        try
        {
            var root = temp.FullName;
            var row = new SteamAppStats("123", "Example", root, "", 1, 4, 0, 0, 0, 0, "", false, []);
            Assert.False(UniversalGameUpdaterService.SteamMatches(row, "543", root));
            Assert.False(UniversalGameUpdaterService.SteamMatches(row, "123", root + "-2"));
            Assert.True(UniversalGameUpdaterService.SteamMatches(row, "123", root));
            File.WriteAllText(Path.Combine(root, "goggame-1.info"), """{"gameId":1,"rootGameId":123,"buildId":99}""");
            File.WriteAllText(Path.Combine(root, "goggame-123.info"), """{"gameId":123,"rootGameId":123,"version":2,"buildId":"100"}""");
            var result = UniversalGameUpdaterService.ReadStandaloneGogDiskMetadata(root);
            Assert.Equal("123", result.ProductId);
            Assert.Equal("100", result.BuildId);
            Assert.Equal("", result.Version);
            var store = temp.CreateSubdirectory(".egstore");
            File.WriteAllText(Path.Combine(store.FullName, "one.mancpn"), """{"AppName":"example"}""");
            Assert.Equal("example", UniversalGameUpdaterService.EpicDiskId(root));
            File.WriteAllText(Path.Combine(store.FullName, "two.mancpn"), """{"AppName":"other"}""");
            Assert.Empty(UniversalGameUpdaterService.EpicDiskId(root));
        }
        finally { temp.Delete(true); }
    }


    [Fact]
    public void BatchLimitAndAmbiguityApplyToAllPackageTypes()
    {
        const string repo = "example/product";
        static UpstreamUpdateCandidate Item(string file, long bytes, bool patch) => new()
        {
            Kind = "github-release", DetectedVersion = "1.1", ReleaseTitle = file,
            IsNewerThanLocal = true, IsPatchOnly = patch, SizeBytes = bytes,
            Links = [new() { Uri = "https://github.com/example/product/releases/download/v1.1/" + file }]
        };
        static UniversalGameUpdaterService.DownloadOffer? Choose(bool full, params UpstreamUpdateCandidate[] input) =>
            UniversalGameUpdaterService.DownloadChoice("a", "Game", "current", repo, 12, full, input, out _);
        var small = Item("tiny-delta.zip", 11_000_000_000, true);
        var big = Item("big.zip", 13_000_000_000, false);
        var other = Item("full.zip", 10_000_000_000, false);
        var unknown = Item("unknown-delta.zip", 0, true);
        Assert.Null(Choose(true, big, unknown));
        Assert.Null(Choose(false, other));
        Assert.Null(Choose(false, unknown));
        Assert.False(UniversalGameUpdaterService.WithinBudget(0, 0));
        Assert.False(UniversalGameUpdaterService.WithinBudget(12_000_000_001, 12));
        Assert.True(UniversalGameUpdaterService.WithinBudget(12_000_000_000, 12));
        Assert.Equal("tiny-delta.zip", Choose(false, small, big, unknown, other)?.Label);
        Assert.Equal("full.zip", Choose(true, other, big)?.Label);
        Assert.Null(Choose(false, small, Item("second-delta.zip", 9_000, true)));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate("github-release", "full.zip", false));
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate("github-release", "delta.zip", true));
        Assert.Equal("launcher", UniversalGameUpdaterService.ClassifyUpdateDelivery("Steam", true, true, null).Type);
    }


    [Fact]
    public void WinGetOffersAreScopedAndBoundToVersionPairs()
    {
        const string output = "Name ID Version Verfügbar\n-----------------------\nExample product Test.Name 2.4.0 3.1.0\n1 Aktualisierungen verfügbar.\n";
        var at = DateTime.UtcNow;
        var check = CompanionReview.Scan(true, false, 0, output, "", at);
        Assert.Equal("ok", check.Status);
        Assert.Equal(at, check.CheckedAtUtc);
        Assert.Equal("2.4.0", Assert.Single(check.Rows).Installed);
        Assert.Equal("unreadable", CompanionReview.Scan(true, false, 0, output.Replace("Test.Name", "Test.N…"), "", at).Status);
        Assert.Equal("timed-out", CompanionReview.Scan(true, true, 0, output, "", at).Status);
        Assert.Equal("failed", CompanionReview.Scan(true, false, 1, output, "", at).Status);
        Assert.Equal("changed", CompanionReview.Decision("A", "1", "2", "A", "1", "3", false));
        Assert.Equal("running", CompanionReview.Decision("A", "1", "2", "A", "1", "2", true));
        Assert.Equal("ready", CompanionReview.Decision("A", "1", "2", "A", "1", "2", false));
        Assert.False(CompanionSetupService.VerifyPackageVersion(output, "Test.Name", "3.1.0"));
        Assert.True(CompanionSetupService.VerifyPackageVersion(output, "Test.Name", "2.4.0"));
        var mpv = new CompanionReview.Approval("mpv","1.0","2.0","shinchiro.mpv",@"X:\Portable\mpv.exe","1.0");
        Assert.True(CompanionReview.SameExecutable(mpv,mpv.ExePath,"1.0"));
        Assert.False(CompanionReview.SameExecutable(mpv,@"X:\System\mpv.exe","1.0"));
        Assert.False(CompanionReview.SameExecutable(mpv,mpv.ExePath,"1.1"));
        Assert.False(CompanionReview.ReachedOffer(mpv,mpv.ExePath,""));
        Assert.False(CompanionReview.ReachedOffer(mpv,mpv.ExePath,"1.0"));
        Assert.False(CompanionReview.ReachedOffer(mpv,@"X:\System\mpv.exe","2.0"));
        Assert.True(CompanionReview.ReachedOffer(mpv,mpv.ExePath,"2.0.0.0"));
        Assert.True(CompanionSetupService.DetectIfWingetTargetRunning("shinchiro.mpv","Player",new HashSet<string>{"mpv"}).IsRunning);
        Assert.Empty(CompanionReview.Approvals(JsonSerializer.SerializeToElement(new { ids = new[] { "A" } })));
        var valid = JsonSerializer.SerializeToElement(new { approved = new[] { new { id = "tool", installed = "1", offered = "2", packageId = "App.Id" } } });
        Assert.Equal("App.Id", Assert.Single(CompanionReview.Approvals(valid)).PackageId);
    }


    [Fact]
    public void AddonEvidenceRequiresMatchingBaseGameAndDirectory()
    {
        var temp = Directory.CreateTempSubdirectory("ucc-local-addons-");
        try
        {
            string root = temp.FullName, game = Path.Combine(root, "steamapps", "common", "Game");
            const string data = """ "appid" "100" "installdir" "Game" """;
            Assert.True(DlcAndIntegrityService.MatchesSteamManifest(root, data, "100", game));
            Assert.False(DlcAndIntegrityService.MatchesSteamManifest(root, data, "100", game + "-2"));
            Assert.False(DlcAndIntegrityService.MatchesSteamManifest(root, data, "101", game));
            string cache = Path.Combine(root, "local-apps.json");
            File.WriteAllText(cache, """{"Apps":[{"AppId":10,"Type":"game","Name":"Title"},{"AppId":11,"Type":"DLC","Name":"Add-on"},{"AppId":12,"Type":"dlc","Name":"Other"}]}""");
            Assert.Equal("Add-on", Assert.Single(DlcAndIntegrityService.ReadOfflineDlcMatches(cache, ["10", "11"])).Name);
            File.WriteAllText(Path.Combine(root, "goggame-1.info"), """{"gameId":1,"rootGameId":1}""");
            File.WriteAllText(Path.Combine(root, "goggame-2.info"), """{"gameId":2,"rootGameId":1}""");
            File.WriteAllText(Path.Combine(root, "goggame-3.info"), """{"gameId":3,"rootGameId":4}""");
            Assert.Equal("2", Assert.Single(DlcAndIntegrityService.ScanLocalGogDlcManifests(root)).Id);
        }
        finally { temp.Delete(true); }
    }

    [Theory]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,true,true)]
    [InlineData(false,false,false)]
    public void SharingNeedsAnExplicitStartupDecision(bool enabled,bool restart,bool expected)
    {
        var room=new PartyConfigState {P2pServerEnabled=enabled,HostingChosen=true,StartRoomWithUcc=restart,LanBroadcastRelayEnabled=true};
        room.RestoreStartupChoice();
        Assert.Equal(expected,room.P2pServerEnabled);
        Assert.False(room.LanBroadcastRelayEnabled);
        var phone=new LanRemoteConfig {Enabled=enabled, StartWithUcc=restart};
        Assert.Equal(expected,phone.RestoreStartupChoice());
        Assert.Equal(expected,phone.Enabled);
    }

    [Theory]
    [InlineData(0.99999,"downloading",false)]
    [InlineData(1.0,"checkingUP",false)]
    [InlineData(1.0,"error",false)]
    [InlineData(1.0,"missingFiles",false)]
    [InlineData(1.0,"stalledUP",true)]
    [InlineData(1.0,"stoppedUP",true)]
    [InlineData(1.0,"uploading",true)]
    public void FinishRequiresACompletedState(double progress,string state,bool expected)
    {
        Assert.Equal(expected,DownloadsTrackerService.DownloadComplete(progress,state));
        Assert.False(new KeyboardMediaConfig().StartKeyboardHelper);
    }

    [Fact]
    public async Task StopAndDisposeWinAgainstDelayedListenerStartup()
    {
        var gate=new SharingGate();
        bool hosted=false;
        var binding=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start=gate.ChangeAsync(async ()=>{started.SetResult();await binding.Task;hosted=true;return true;},startup:true);
        await started.Task;
        var stop=gate.ChangeAsync(()=>{hosted=false;return Task.FromResult(true);});
        Assert.False(stop.IsCompleted);
        binding.SetResult();
        Assert.True(await start);
        Assert.True(await stop);
        Assert.False(hosted);
        Task<bool> Open(){hosted=true;return Task.FromResult(true);}
        Assert.False(await gate.ChangeAsync(Open,startup:true));
        Assert.False(hosted);
        Assert.True(await gate.ChangeAsync(Open));
        Assert.True(hosted);
        Assert.True(await gate.ChangeAsync(()=>{hosted=false;return Task.FromResult(true);},shutdown:true));
        Assert.False(await gate.ChangeAsync(Open));
        Assert.False(hosted);
    }

    [Fact]
    public void CaptureChecksTracksAndNegotiatedFormatSeparatelyFromOptions()
    {
        AvOutput speakers=new("id","Speakers",2,48000,true,true,false);
        var live=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>("""
        {"current-ao":"wasapi","audio-channels":"auto-safe","audio-normalize-downmix":true,
         "audio-params":{"samplerate":48000,"format":"floatp","channels":"5.1","channel-count":6},
         "audio-out-params":{"samplerate":48000,"format":"float","channels":"stereo","channel-count":2},
         "current-tracks/audio":{"id":1,"selected":true,"lang":"eng"}}
        """)!;
        var actual=CinemaAndSystemService.ReadAudio(live,new(),speakers);
        Assert.NotNull(actual);
        Assert.True(actual.Downmix);
        Assert.Contains("5.1 48000 Hz → stereo 48000 Hz",actual.Label);
        Assert.Null(CinemaAndSystemService.ReadAudio(live,new(),speakers with {Muted=true}));
        Assert.Null(CinemaAndSystemService.ReadAudio(live,new(),speakers with {InUse=false}));
        live["current-tracks/audio"]=JsonSerializer.SerializeToElement(new {id=2,selected=true,lang="de"});
        Assert.NotEqual(actual.Track,CinemaAndSystemService.ReadAudio(live,new(),speakers)?.Track);
        live["audio-channels"]=JsonSerializer.SerializeToElement("5.1");
        Assert.Null(CinemaAndSystemService.ReadAudio(live,new(){Layout="5.1"},speakers));
        live["audio-out-params"]=live["audio-params"];
        Assert.Null(CinemaAndSystemService.ReadAudio(live,new(){Layout="5.1"},speakers));
        Assert.NotNull(CinemaAndSystemService.ReadAudio(live,new(){Layout="5.1"},speakers with {Channels=6}));
        live.Remove("current-tracks/audio");
        Assert.Null(CinemaAndSystemService.ReadAudio(live,new(){Layout="5.1"},speakers with {Channels=6}));
    }

    [Theory]
    [InlineData("off",false,false,"",true,true)]
    [InlineData("off",false,true,"eng",true,false)]
    [InlineData("de",false,false,"",true,false)]
    [InlineData("de",true,false,"eng",true,false)]
    [InlineData("de",true,false,"deu",false,false)]
    [InlineData("de",true,false,"ger",true,true)]
    [InlineData("en",true,false,"eng",true,true)]
    [InlineData("tr",true,false,"tur",true,true)]
    public void CaptionChoiceRequiresAVisibleMatchingTrack(string request,bool primary,bool second,string language,bool visible,bool expected)
    {
        var live=new Dictionary<string,JsonElement>
        {
            ["sid"]=primary?JsonSerializer.SerializeToElement(1):JsonSerializer.SerializeToElement(false),
            ["secondary-sid"]=second?JsonSerializer.SerializeToElement(2):JsonSerializer.SerializeToElement(false),
            ["sub-visibility"]=JsonSerializer.SerializeToElement(visible)
        };
        if(primary)live["current-tracks/sub"]=JsonSerializer.SerializeToElement(new {id=1,selected=true,lang=language});
        Assert.Equal(expected,CinemaAndSystemService.CaptionsMatch(live,request,null,out _));
    }

    [Fact]
    public void SidecarReplacementInvalidatesEvidenceRegardlessOfModifiedDate()
    {
        var root=Directory.CreateTempSubdirectory("ucc-subs-");
        try
        {
        string video=Path.Combine(root.FullName,"Film.2026.mkv"),sub=Path.ChangeExtension(video,"de.srt");
        File.WriteAllText(video,"fixture");
        File.WriteAllText(sub,"scene A");
        var modified=File.GetLastWriteTimeUtc(sub);
        string before=CinemaAndSystemService.VideoStamp(video);
        File.WriteAllText(sub,"scene B");
        File.SetLastWriteTimeUtc(sub,modified);
        Assert.NotEmpty(before);
        Assert.NotEqual(before,CinemaAndSystemService.VideoStamp(video));
        var live=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>("""
        {"sid":1,"secondary-sid":false,"sub-visibility":true,
         "current-tracks/sub":{"id":1,"selected":true,"external-filename":"Film.de.srt"}}
        """)!;
        Assert.True(CinemaAndSystemService.CaptionsMatch(live,"de","Film.de.srt",out _));
        Assert.False(CinemaAndSystemService.CaptionsMatch(live,"de","Other.de.srt",out _));
        }
        finally {root.Delete(true);}
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisconnectUsesThePreviousRouteEvenWhenScreenFollowIsDisabled(bool follow)
    {
        AvOutput a=new("a","A",2,48000,true,true,false),b=new("b","B",2,48000,false,false,false);
        AvProfile p=new(){Follow=follow,PauseOnDisconnect=true};
        Assert.False(CinemaAndSystemService.ShouldPauseForLoss(p,"a",[a,b]));
        Assert.True(CinemaAndSystemService.ShouldPauseForLoss(p,"a",[b with {Primary=true}]));
        Assert.True(CinemaAndSystemService.ShouldPauseForLoss(p with {Route="b"},"a",[a]));
        Assert.False(CinemaAndSystemService.ShouldPauseForLoss(p with {Route="b"},"a",[b with {Primary=true}]));
        Assert.False(CinemaAndSystemService.ShouldPauseForLoss(p with {PauseOnDisconnect=false},"a",[]));
        const string endpoint="{00112233-ABCD-EF01-2345-678901234567}";
        Assert.Equal("wasapi/"+endpoint,CinemaAndSystemService.WasapiRoute("{0.0.0.00000000}."+endpoint));
        Assert.Null(CinemaAndSystemService.WasapiRoute(endpoint+" --option"));
    }

    [Fact]
    public void MovieSceneNeverSubstitutesSpeakersForHeadphones()
    {
        static AvOutput Out(string label)=>new("{0.0.0.00000000}."+Guid.NewGuid().ToString("B"),label,2,48000,false,false,false);
        var rear=Out("Lautsprecher (Realtek(R) Audio)");
        var room=Out("Kopfhörer (Realtek(R) Audio)");
        var tv=Out("LG TV SSCR2");
        var virtualDevice=Out("Headphones (Steam Streaming)");
        var match=CinemaAndSystemService.MatchSceneOutputs(new(),[rear,room,tv,virtualDevice],true,null);
        Assert.Equal(rear,match.Headphones);
        Assert.Null(match.SecondHeadphones);
        Assert.Equal(tv,match.Tv);
        Assert.NotNull(CinemaAndSystemService.ScenePlan("CoupleCouchTv",match).Error);
        var dual=CinemaAndSystemService.ScenePlan("TvPlusSpeakersCinema",match);
        Assert.Equal(room,dual.Mirror);
        Assert.Equal(tv,dual.Source);
        Assert.Null(dual.Error);
        var off=match with {Tv=null};
        Assert.Null(CinemaAndSystemService.ScenePlan("TvPlusSpeakersCinema",off,true).Error);
        Assert.NotNull(CinemaAndSystemService.ScenePlan("TvPlusSpeakersCinema",off).Error);
        Assert.NotNull(CinemaAndSystemService.ScenePlan("TvSpeakersCinema",match with {Tv=tv with {Muted=true}}).Error);
        var custom=CinemaAndSystemService.MatchSceneOutputs(new(Tv:rear.Id),[tv,room],false,null);
        Assert.Null(custom.Tv);
        var a=Out("USB Headset");var b=Out("Wired Headphones");
        Assert.Null(CinemaAndSystemService.MatchSceneOutputs(new(),[a,b],false,null).Headphones);
        var configured=CinemaAndSystemService.MatchSceneOutputs(new(Headphones:a.Id),[b,a],false,null);
        Assert.Equal(b,CinemaAndSystemService.ScenePlan("CoupleCouchTv",configured).Mirror);
    }

    [Fact]
    public void MovieLanguageChangesAreIndependentOfExternalPlayers()
    {
        var st=new CinemaUserState {OutputRoles=new(Tv:"{0.0.0.00000000}."+Guid.NewGuid().ToString("B"))};
        string before=st.OutputRoles.Tv;
        var patch=JsonSerializer.SerializeToElement(new {preferredAudioLang="tr",dualSubMode="off",outputRoles=new {speakers=""}});
        var edits=CinemaAndSystemService.PrepareCinemaChanges(patch,st,()=>throw new InvalidOperationException(),out bool save);
        Assert.True(save);
        Assert.True(st.DualSubExplicit);
        Assert.Empty(edits);
        Assert.Equal("tr",st.PreferredAudioLang);
        Assert.Equal(before,st.OutputRoles.Tv);
        var mpc=JsonSerializer.SerializeToElement(new {fontSize=28,audioSyncDelayMs=80});
        var writes=CinemaAndSystemService.PrepareCinemaChanges(mpc,st,()=>null,out save);
        Assert.False(save);
        Assert.Equal(3,writes.Count);
        Assert.All(writes,w=>Assert.Contains("MPC-HC",w.Path));
        Assert.Throws<InvalidDataException>(()=>CinemaAndSystemService.PrepareCinemaChanges(mpc,st,()=>"1;2",out _));
        var invalid=JsonSerializer.SerializeToElement(new {outputRoles=new {tv="{0.0.1.00000000}."+Guid.NewGuid().ToString("B")}});
        Assert.Throws<InvalidDataException>(()=>CinemaAndSystemService.PrepareCinemaChanges(invalid,st,()=>null,out _));
    }

    [Fact]
    public void UpscalingConsidersTheFittedFrameAndExpansionRequiresHdr()
    {
        var movie=new AvMedia(1440,1080,"bt709","bt709","yuv420p","progressive",false,"24/1",[],[],"metadata");
        var desk=new AvScreen("Desk",144,900,true,1920,1080);
        Assert.False(CinemaAndSystemService.NeedsUpscaling(movie,desk));
        Assert.True(CinemaAndSystemService.NeedsUpscaling(movie,desk with {Width=3840,Height=2160}));
        var effect=new AvProfile {Picture="expand"};
        Assert.Equal("yes",CinemaAndSystemService.AvOptions(movie,desk,effect,null,false)["inverse-tone-mapping"]);
        foreach(var display in new[]{desk with {Hdr=false},desk with {Hdr=null}})
            Assert.Equal("no",CinemaAndSystemService.AvOptions(movie,display,effect,null,false)["inverse-tone-mapping"]);
        Assert.Equal("no",CinemaAndSystemService.AvOptions(movie,desk,new(),null,false)["inverse-tone-mapping"]);
        Assert.Equal("no",CinemaAndSystemService.AvOptions(movie with {Transfer="smpte2084"},desk,effect,null,false)["inverse-tone-mapping"]);
    }

    [Fact]
    public async Task SubtitlesRequireFullPathPlayerAndTimingEvidence()
    {
        string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        string file=Path.Combine(folder,"release","video.mkv");
        var snap=new Dictionary<int,JsonElement>{{1,JsonSerializer.SerializeToElement(file)},{2,JsonSerializer.SerializeToElement(337)}};
        Assert.True(CinemaAndSystemService.SubtitleSessionIsCurrent(snap,file,337));
        Assert.False(CinemaAndSystemService.SubtitleSessionIsCurrent(snap,Path.Combine(folder,"other","video.mkv"),337));
        Assert.False(CinemaAndSystemService.SubtitleSessionIsCurrent(snap,file,338));
        Assert.False(CinemaAndSystemService.SubtitleSessionIsCurrent(snap,"video.mkv",337));
        Assert.False(CinemaAndSystemService.TimingSupported(new(1,0,"exact_moviehash",0,0,false)));
        Assert.False(CinemaAndSystemService.TimingSupported(new(1,0,"insufficient-reference",0,0,false)));
        Assert.False(CinemaAndSystemService.TimingSupported(new(1,0,"unverified-cut",20,.4,false)));
        Assert.True(CinemaAndSystemService.TimingSupported(new(1,0,"already-aligned",90,.9,false)));
        Assert.True(CinemaAndSystemService.TimingSupported(new(1,500,"consistent-offset-or-drift",120,.75,true)));
        Directory.CreateDirectory(folder);
        try
        {
            string sub=Path.Combine(folder,"video.de.srt");
            await CinemaAndSystemService.StoreSubtitleAsync(sub,"one",false);
            await Assert.ThrowsAsync<IOException>(()=>CinemaAndSystemService.StoreSubtitleAsync(sub,"two",false));
            Assert.Equal("one",await File.ReadAllTextAsync(sub));
            await CinemaAndSystemService.StoreSubtitleAsync(sub,"two",true);
            await CinemaAndSystemService.StoreSubtitleAsync(sub,"three",true);
            Assert.Equal("three",await File.ReadAllTextAsync(sub));
            Assert.Equal("one",await File.ReadAllTextAsync(sub+".ucc_sub_bak"));
            Assert.Contains(Directory.GetFiles(folder,"*.ucc_sub_bak*"),f=>File.ReadAllText(f)=="two");
            Assert.Empty(Directory.GetFiles(folder,"*.tmp"));
        }
        finally {Directory.Delete(folder,true);}
    }

    [Fact]
    public void FullGermanTrackPrecedesOtherLanguagesAndForcedOrCommentaryTracksAreSkipped()
    {
        AvTrack[] tracks=[
            new(2,"hdmv_pgs_subtitle","ger",0){Partial=true},
            new(4,"subrip","eng",0),
            new(3,"subrip","deu",0)
        ];
        Assert.Equal(3,CinemaAndSystemService.TimingReference(tracks)?.Index);
        Assert.Equal(4,CinemaAndSystemService.TimingReference(tracks[..2])?.Index);
        Assert.Null(CinemaAndSystemService.TimingReference(tracks[..1]));
        Assert.True(CinemaAndSystemService.PartialTrackTitle("German • Forced"));
        Assert.True(CinemaAndSystemService.PartialTrackTitle("Regiekommentar"));
        Assert.False(CinemaAndSystemService.PartialTrackTitle("German SDH"));
        Assert.InRange(UniversalSubtitleMatchAndSyncEngine.PacketTimeout(24900000000),160000,240000);
        Assert.Equal(240000,UniversalSubtitleMatchAndSyncEngine.PacketTimeout(long.MaxValue));
    }

    [Fact]
    public void GuardChangesOnlyNeededDirectionsAndPreservesConcurrentEdits()
    {
        BandwidthCaps original=new(0,8192);
        var target=original.DuringGame(new(4096,16384));
        Assert.Equal(new BandwidthCaps(4096,8192),target);
        Assert.Equal(original,original.DuringGame(new(0,0)));
        var patch=DownloadsTrackerService.RatePatch(true,original,target);
        Assert.Single(patch);
        Assert.Equal(4096,patch["alt_dl_limit"]);
        var lease=new BandwidthLease("client",true,original,target,true);
        Assert.Equal(original,lease.Restore(target));
        Assert.Equal(new BandwidthCaps(0,2048),lease.Restore(new(4096,2048)));
        Assert.Equal(new BandwidthCaps(3072,2048),lease.Restore(new(3072,2048)));
        Assert.Empty(DownloadsTrackerService.RatePatch(false,target,target));
        Assert.Throws<InvalidDataException>(()=>original.DuringGame(new(1,128)));
    }

    [Theory]
    [InlineData("{}",null)]
    [InlineData("{\"downloadLimitBytes\":0}",0L)]
    [InlineData("{\"downloadLimitKbps\":123}",125952L)]
    [InlineData("{\"downloadLimitKbps\":2097152}",null)]
    [InlineData("{\"downloadLimitKbps\":9223372036854775807}",null)]
    [InlineData("{\"downloadLimitBytes\":-1}",null)]
    [InlineData("{\"downloadLimitBytes\":1025}",null)]
    [InlineData("{\"downloadLimitBytes\":\"unlimited\"}",null)]
    [InlineData("{\"downloadLimitBytes\":0,\"downloadLimitKbps\":128}",null)]
    public void IncompleteOrMalformedLimitsNeverRemoveAThrottle(string json,long? bytes)
    {
        using var doc=JsonDocument.Parse(json);
        Assert.Equal(bytes,DownloadsTrackerService.LimitBytes(doc.RootElement,"download"));
        Assert.Null(DownloadsTrackerService.LimitBytes(doc.RootElement,"upload"));
        Assert.Throws<InvalidDataException>(()=>DownloadsTrackerService.RatePair(doc.RootElement,"dl_limit","up_limit"));
    }

    [Fact]
    public void OpeningUccDoesNotOptIntoThirdPartyRateOrProcessChanges()
    {
        Assert.False(new TorrentPingGuardConfig().AutoGamePingGuardEnabled);
        var startup=new Wave7StudioConfig();
        Assert.False(startup.AutoUnloadAiVramOnGameLaunch);
        Assert.False(startup.FullStopLlamaSubprocessOnGameLaunch);
    }

    [Fact]
    public void NoRestoreWithoutAnOwnedAndUnchangedField()
    {
        Assert.False(new AutoTuneRestorePersistenceState().AutoRestoreOnExit);
        var p=new AutoTunePreSessionSnapshot{ExpectedPlayer=@"C:\fixture\app.exe",StartedBy="old"};
        Assert.False(AutoOptimizerAndNotificationsService.OwnsSession(p,"current"));
        p.StartedBy="current";
        p.Review=true;
        Assert.False(AutoOptimizerAndNotificationsService.OwnsSession(p,"current"));
        p.Review=false;
        Assert.True(AutoOptimizerAndNotificationsService.OwnsSession(p,"current"));
        Assert.False(AutoOptimizerAndNotificationsService.MayRestoreField("Desk","TV","Dual"));
        Assert.False(AutoOptimizerAndNotificationsService.MayRestoreField("Desk","",""));
        Assert.False(AutoOptimizerAndNotificationsService.MayRestoreField("TV","TV","TV"));
        Assert.True(AutoOptimizerAndNotificationsService.MayRestoreField("Desk","TV","TV"));
    }


    [Fact]
    public void StartupClockCapturesOnlyObservedFirstMilestones()
    {
        string key="test-"+Guid.NewGuid().ToString("N");
        Assert.False(StartupTimeline.Snapshot().ContainsKey(key));
        StartupTimeline.Mark(key);
        long origin=StartupTimeline.Snapshot()[key];
        Assert.InRange(origin,0,(long)StartupTimeline.Elapsed.TotalMilliseconds);
        StartupTimeline.Mark(key);
        var map=StartupTimeline.Snapshot();
        Assert.Equal(origin,map[key]);
        Assert.True(map.Values.SequenceEqual(map.Values.Order()));
        map.Clear();
        Assert.Equal(origin,StartupTimeline.Snapshot()[key]);
    }

    [Fact]
    public void DisabledOrUnknownWindowsStartupApprovalsPreventAutomaticMigration()
    {
        Assert.False(NativeAutomationWatchersService.StartupApprovalBlocked(null));
        foreach(uint known in new uint[]{2,6})
            Assert.False(NativeAutomationWatchersService.StartupApprovalBlocked(BitConverter.GetBytes(known)));
        foreach(uint other in new uint[]{0,3,7,9,258,65535})
            Assert.True(NativeAutomationWatchersService.StartupApprovalBlocked(BitConverter.GetBytes(other)));
        Assert.True(NativeAutomationWatchersService.StartupApprovalBlocked(new byte[]{2,0}));
        Assert.True(NativeAutomationWatchersService.StartupApprovalBlocked("unknown"));
    }


    [Fact]
    public void ProcessIdentityRejectsReusedPidOrOldGameAndUnrelatedInstalls()
    {
        const string exe=@"E:\Game\Title.exe";
        var requested=new DateTime(2026,1,1,12,30,0,DateTimeKind.Utc);
        var found=new GameImage(exe,823,requested.AddSeconds(3));
        Assert.True(GameStart.Matches(exe.ToLowerInvariant(),found,requested));
        Assert.True(GameStart.Matches(exe,found,requested,823,found.StartedUtc));
        Assert.False(GameStart.Matches(exe,found with {Pid=524},requested,823,found.StartedUtc));
        Assert.False(GameStart.Matches(exe,found with {StartedUtc=found.StartedUtc.AddSeconds(5)},requested,823,found.StartedUtc));
        Assert.False(GameStart.Matches(exe,found with {StartedUtc=requested.AddSeconds(-1)},requested));
        Assert.False(GameStart.Matches(exe,found with {Path=@"Z:\Backup\Title.exe"},requested));
        Assert.False(GameStart.Matches(exe,found with {Path=@"E:\Game\CrashReporter.exe"},requested));
        Assert.False(GameStart.Matches(exe,found with {Pid=0},requested));
        Assert.Equal(exe,GameStart.Target(@"E:\Game\bin\..\Title.exe"));
        foreach(var invalid in new[]{@"E:\Steam\steam.exe",@"E:\Game\UnityCrashHandler64.exe","Title.exe","https://example.com/a.exe","steam://rungameid/1000",""})
            Assert.Empty(GameStart.Target(invalid));
        Assert.True(GameStart.ValidApp("Product.Hash8_2024!Game"));
        Assert.False(GameStart.ValidApp("Product.Hash8_2024!"));
        Assert.False(GameStart.ValidId("1234?launch=other"));
    }

    [Fact]
    public void ExactImageWorksOnThisTestProcessWithoutStartingAnything()
    {
        var image=GameStart.Read(Environment.ProcessId);
        Assert.True(image.HasValue);
        Assert.Equal(Environment.ProcessId,image.Value.Pid);
        Assert.Equal(GameStart.Target(Environment.ProcessPath),image.Value.Path,ignoreCase:true);
        Assert.Equal(image,GameStart.Find(image.Value.Path,default,image.Value.Pid,image.Value.StartedUtc));
        Assert.Null(GameStart.Find(image.Value.Path,DateTime.UtcNow.AddSeconds(1),image.Value.Pid));
    }

    [Fact]
    public void PlaytimeMetricsIgnoreOtherSessionsAndRepeatedOrStaleFrames()
    {
        FrameReading a=new(124,"PresentMon",7,10240,114,1000,114.0);
        Assert.True(GameStart.CurrentFrame(a,124,10000,10500));
        Assert.False(GameStart.CurrentFrame(a,99,10000,10500));
        Assert.False(GameStart.CurrentFrame(a,124,10240,10500));
        Assert.False(GameStart.CurrentFrame(a,124,10000,14240));
        Assert.False(GameStart.CurrentFrame(a,124,10000,10040));
        Assert.False(GameStart.CurrentFrame(a with {Fps=double.NaN},124,10000,10500));
    }


    [Theory]
    [InlineData(0,0)]
    [InlineData(23.976,23)]
    [InlineData(24,23)]
    [InlineData(59.94,57)]
    [InlineData(115,110)]
    [InlineData(119.88,116)]
    [InlineData(120,116)]
    [InlineData(144,138)]
    [InlineData(240,230)]
    [InlineData(480,460)]
    public void AutomaticSessionLimitFollowsActualMode(double refresh,int expected)
    {
        var policy=new AvProfile {TargetFps=0,UnityDisplay="desktop",PaceSession=true};
        var screen=new AvScreen("Personal",(int)Math.Round(refresh),0,null){RefreshHz=refresh};
        var plan=GameSessionOptimizer.Build(policy,screen,false,true,true,false,false);
        Assert.Equal(expected,plan.TargetFps);
        Assert.Equal(0,policy.TargetFps);
        Assert.Equal("",plan.UnityArguments);
        Assert.InRange(GameSessionOptimizer.Build(policy with {TargetFps=650},screen,false,false,true,false,false).TargetFps,0,(int)refresh);
    }

    [Fact]
    public void SameFilenameInAnotherInstallationMakesRtssAmbiguous()
    {
        const string first=@"E:\Game\Title.exe";
        const string second=@"F:\Another\Title.exe";
        var origins=GameCapProfiles.Index([first,first.ToLowerInvariant(),@"E:\Different\Other.exe"]);
        Assert.True(GameCapProfiles.Unique(first,origins));
        Assert.False(GameCapProfiles.Unique(second,origins));
        var ambiguous=GameCapProfiles.Index([first,second]);
        Assert.False(GameCapProfiles.Unique(first,ambiguous));
        Assert.False(GameCapProfiles.Unique(second,ambiguous));
        Assert.False(GameCapProfiles.Unique("",origins));
    }

    [Fact]
    public void RtssTemplateEditKeepsOtherProfilesAndZeroRequiresReviewAndCanUndo()
    {
        string folder=Directory.CreateTempSubdirectory("ucc-caps-").FullName;
        string file=Path.Combine(folder,"test.json");
        const string game=@"E:\Game\Main.exe";
        const string seed="""{"caps":[{"file":"Main.exe.cfg","limits":{"4K240":230,"TV120":116,"other":17}},{"file":"Other.exe.cfg","limits":{"4K240":60}}],"additional":true}""";
        try
        {
            File.WriteAllText(file,seed);
            string before=GameCapProfiles.Stamp(file);
            GameCapProfiles.Edit(file,game,"Title",before,new(0,0,0));
            string after=GameCapProfiles.Stamp(file);
            Assert.NotEqual(before,after);
            var revised=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
            var caps=revised["caps"]!;
            Assert.True(GameCapProfiles.CanUndo(caps[0]!.AsObject()));
            Assert.Equal(0,caps[0]!["limits"]!["TV120"]!.GetValue<int>());
            Assert.Equal(17,caps[0]!["limits"]!["other"]!.GetValue<int>());
            Assert.Equal(60,caps[1]!["limits"]!["4K240"]!.GetValue<int>());
            Assert.Throws<InvalidOperationException>(()=>GameCapProfiles.Edit(file,game,"Title",before,null));
            Assert.Throws<InvalidDataException>(()=>GameCapProfiles.Edit(file,game,"Title",after,new(1,-1,230)));
            GameCapProfiles.Edit(file,game,"Title",after,null);
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(seed),System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))));
            const string fresh=@"C:\Demo\Added.exe";
            GameCapProfiles.Edit(file,fresh,"Added",GameCapProfiles.Stamp(file),new(60,60,60));
            GameCapProfiles.Edit(file,fresh,"Added",GameCapProfiles.Stamp(file),null);
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(seed),System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))));
        }
        finally {Directory.Delete(folder,true);}
    }

    [Fact]
    public void RecipeLimitExpiresWithProcessAndNeedsMatchingFile()
    {
        var image=GameStart.Read(Environment.ProcessId)!.Value;
        try
        {
            GameCapProfiles.Attach(image,72);
            Assert.Equal(72,GameCapProfiles.OverrideFor(image.Path,image.Pid));
            Assert.Null(GameCapProfiles.OverrideFor(@"D:\Fake\Name.exe",image.Pid));
            GameCapProfiles.Forget(image.Pid,image.StartedUtc.AddSeconds(-1));
            Assert.Equal(72,GameCapProfiles.OverrideFor(image.Path,image.Pid));
        }
        finally {GameCapProfiles.Forget(image.Pid,image.StartedUtc);}
        Assert.Null(GameCapProfiles.OverrideFor(image.Path,image.Pid));
    }

    [Theory]
    [InlineData(@"C:\Title\NUL.exe")]
    [InlineData(@"C:\Title\PrN.log.exe")]
    [InlineData(@"C:\Title\CoM1.exe")]
    [InlineData(@"C:\Title\LPT¹.exe")]
    [InlineData(@"C:\NUL\title.exe")]
    public void ReservedFileNamesCannotConfirmAGameLaunch(string path) => Assert.Empty(GameStart.Target(path));

    [Fact]
    public void PassiveRecordsRejectAmbiguousBooleanFlagsWithoutBreakingLaterRows()
    {
        foreach(string key in new[]{"isInstalled","isEmulatorRom","avPrimary"})
        {
            var g=new System.Text.Json.Nodes.JsonObject {["isInstalled"]=true};
            Assert.True(PlayniteParityService.PassiveEligible(g));
            g[key]=new System.Text.Json.Nodes.JsonArray();
            Assert.False(PlayniteParityService.PassiveEligible(g));
            g[key]="false";
            Assert.False(PlayniteParityService.PassiveEligible(g));
        }
    }

    [Fact]
    public void IncidentReviewMustMatchTheCurrentObservation()
    {
        var temp=Directory.CreateTempSubdirectory("ucc-incident-");
        try
        {
            const string key="game-a";
            string path=Path.Combine(temp.FullName,"event.json");
            GameIncident.Record(path,key,"The active graphics driver reported an error.");
            var first=GameIncident.Open(path,key)!;
            Assert.False(GameIncident.Acknowledge(path,key,"older"));
            Assert.True(GameIncident.Acknowledge(path,key,first.Id));
            Assert.Null(GameIncident.Open(path,key));
            GameIncident.Record(path,key,"A new error occurred.");
            Assert.False(GameIncident.Acknowledge(path,key,first.Id));
            Assert.NotEqual(first.Id,GameIncident.Open(path,key)!.Id);
            File.WriteAllText(path,JsonSerializer.Serialize(first with {Reviewed=DateTime.UnixEpoch}));
            Assert.Empty(GameIncident.Open(path,key)!.Id);
            File.WriteAllText(path,JsonSerializer.Serialize(first with {Observation=""}));
            Assert.False(GameIncident.Acknowledge(path,key,first.Id));
        }
        finally {temp.Delete(true);}
    }

    [Fact]
    public async Task SubtitleReviewDoesNotGuessAnEpisodeAndDetectsReplacedOrEditedFiles()
    {
        var temp=Directory.CreateTempSubdirectory("ucc-timing-");
        try
        {
            string video=Path.Combine(temp.FullName,"Show.S02E1.mkv");
            string actual=Path.ChangeExtension(video,"de.srt");
            string other=Path.Combine(temp.FullName,"Show.S02E10.de.srt");
            string variant=Path.Combine(temp.FullName,"Show.S02E1.part2.de.srt");
            const string srt="1\r\n00:00:10,000 --> 00:00:12,000\r\nGuten Morgen\r\n";
            File.WriteAllText(video,"fixture");
            File.WriteAllText(other,srt);
            File.WriteAllText(variant,srt);
            using var svc=new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
            Assert.Null(Wave4SemanticMediaAndHardwareService.SelectSubtitle(video,null));
            Assert.Null(Wave4SemanticMediaAndHardwareService.SelectSubtitle(video,other));
            Assert.Empty(svc.GetFilmSubtitleFiles(video));
            var missing=JsonSerializer.SerializeToElement(await svc.AutoAlignSubtitleAsync(video));
            Assert.False(missing.GetProperty("ok").GetBoolean());
            Assert.Equal(3,Directory.GetFiles(temp.FullName).Length);
            File.WriteAllText(actual,srt);
            Assert.Equal(actual,Wave4SemanticMediaAndHardwareService.SelectSubtitle(video,null));
            async Task<JsonElement> Run(string? id=null,int ms=400)=>JsonSerializer.SerializeToElement(
                await svc.AutoAlignSubtitleAsync(video,actual,ms,dryRun:id==null,reviewId:id));
            string first=(await Run()).GetProperty("reviewId").GetString()!;
            Assert.Equal(4,Directory.GetFiles(temp.FullName).Length);
            File.WriteAllText(actual,srt+"external");
            Assert.False((await Run(first)).GetProperty("ok").GetBoolean());
            Assert.Equal(srt+"external",File.ReadAllText(actual));
            File.WriteAllText(actual,srt);
            var revised=(await Run()).GetProperty("reviewId").GetString()!;
            Assert.False((await Run(revised,500)).GetProperty("ok").GetBoolean());
            Assert.False((await Run(ms:-11000)).GetProperty("ok").GetBoolean());
            var approved=(await Run()).GetProperty("reviewId").GetString()!;
            Assert.True((await Run(approved)).GetProperty("ok").GetBoolean());
            Assert.False((await Run(approved)).GetProperty("ok").GetBoolean());
            string modified=File.ReadAllText(actual);
            Assert.Contains("00:00:10,400",modified);
            File.WriteAllText(actual,"new version");
            Assert.False(JsonSerializer.SerializeToElement(svc.RollbackAlignedSubtitle(actual)).GetProperty("ok").GetBoolean());
            Assert.Equal("new version",File.ReadAllText(actual));
            Assert.Equal(srt,File.ReadAllText(other));
        }
        finally {temp.Delete(true);}
    }

    [Fact]
    public void PartialSubtitleIsNotShiftedEvenWhenTheOpeningMatches()
    {
        var random=new Random(14);
        long now=0;
        var marks=Enumerable.Range(0,540).Select(i=>now+=random.Next(1500,6000)).ToList();
        var cues=marks.Take(240).Select(x=>x-500).ToList();
        var first=CinemaTiming.MeasureWithCoverage(cues,marks,marks[^1]/1000d);
        Assert.False(first.Reliable);
        Assert.Equal("partial-subtitle",first.Reason);
        Assert.True(CinemaTiming.MeasureWithCoverage(marks.Select(t=>t-500),marks,marks[^1]/1000d).Reliable);
    }

    [Fact]
    public void MusicEndMustMatchTheActivePlaylistEntryAndProgress()
    {
        Assert.True(CinemaAndSystemService.ReachedMusicEnd("eof",2,2,179.75,180,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("eof",2,3,179.75,180,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("eof",2,2,179.75,180,true));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("eof",2,2,70,180,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("eof",2,2,0,0,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("eof",2,2,.08,.28,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("quit",2,2,180,180,false));
        Assert.False(CinemaAndSystemService.ReachedMusicEnd("stop",2,2,180,180,false));
    }

    [Fact]
    public void MusicPreferencesCanRequireDedicatedPlayback()
    {
        var p=new AvProfile();
        Assert.True(p.Valid());
        Assert.False((p with {MusicEngine="unknown"}).Valid());
        Assert.False(CinemaAndSystemService.DedicatedAudio(p));
        foreach(var q in new[]{p with {AudioMs=15},p with {PauseOnDisconnect=true},p with {Route="headset"},p with {Layout="5.1"}})
            Assert.True(CinemaAndSystemService.DedicatedAudio(q));
        for(int i=0;i<=100;i++)
            Assert.Equal(i/100.0,Math.Pow(CinemaAndSystemService.PlayerVolume(i)/100.0,3),9);
    }

    [Fact]
    public void EditionIdentityFollowsTheFolderAndKeepsPositionIndependentPlayback()
    {
        var a=CollectionsAndMusicDlService.EditionKey("Chill",@"D:\A\First.flac");
        var b=CollectionsAndMusicDlService.EditionKey("Chill",@"D:\A\Second.flac");
        var c=CollectionsAndMusicDlService.EditionKey("Chill",@"D:\B\First.flac");
        Assert.Equal(a,b);
        Assert.NotEqual(a,c);
        var track=new OstTrackEntry(6,"First","First.flac",@"D:\A\First.flac","FLAC",4.0);
        Assert.Equal(track.ExperienceKey,(track with {Index=3}).ExperienceKey);
        Assert.NotEqual(track.ExperienceKey,(track with {FilePath=@"D:\B\First.flac"}).ExperienceKey);
    }

    [Fact]
    public void DamagedWatchers_PreserveDisabledStartup_AndOriginalBytes()
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var fresh=NativeAutomationWatchersService.ReadWatcherFile(path);
            Assert.Null(fresh.Recovery);
            Assert.True(fresh.Config.AutoStartOnLogin);
            File.WriteAllText(path,"{");
            var broken=NativeAutomationWatchersService.ReadWatcherFile(path);
            Assert.NotNull(broken.Recovery);
            Assert.False(broken.Config.UseNativeWatchers);
            Assert.False(broken.Config.AutoStartOnLogin);
            File.WriteAllText(path+".prev","{\"AutoStartOnLogin\":false,\"StartInTray\":true}");
            var recovered=NativeAutomationWatchersService.ReadWatcherFile(path);
            Assert.NotNull(recovered.Recovery);
            Assert.True(recovered.Config.StartInTray);
            Assert.False(recovered.Config.AutoStartOnLogin);
            Assert.Equal("{",File.ReadAllText(path));
        }
        finally { File.Delete(path);File.Delete(path+".prev"); }
    }

    [Fact]
    public void Scenes_CheckEveryStepBeforeChanges()
    {
        static string? Check(string id,bool locked=false)=>OccasionsAndEncyclopediaService.Preflight(
            new[]{new OccasionStepConfig{Id="sync_pads"},new OccasionStepConfig{Id=id}},"TV",locked);
        Assert.NotNull(Check("monitor_480"));
        Assert.NotNull(Check("unknown"));
        Assert.NotNull(Check("gpu_quiet",true));
        Assert.Null(Check("gpu_quiet"));
        Assert.False(OccasionsAndEncyclopediaService.StepAccepted(new{ok=false}));
        Assert.False(OccasionsAndEncyclopediaService.StepAccepted(new{message="success"}));
        Assert.True(OccasionsAndEncyclopediaService.StepAccepted(new{ok=true}));
    }
}
