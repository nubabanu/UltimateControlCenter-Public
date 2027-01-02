using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class FilmWorkspaceTests : IDisposable
{
    [Fact]
    public void DialogueMarkersSeparateClockDriftFromCuts()
    {
        var fit=Wave4SemanticMediaAndHardwareService.DialogueFit([[10,12.4],[510,532.4],[1010,1052.4]],9,1100);
        Assert.NotNull(fit);
        Assert.Equal(1.04,fit.Value.Scale,6);
        Assert.Equal(2000,fit.Value.Offset);
        Assert.Null(Wave4SemanticMediaAndHardwareService.DialogueFit([[10,12.4],[510,541],[1010,1052.4]],9,1100));
        Assert.Null(Wave4SemanticMediaAndHardwareService.DialogueFit([[10,12],[12,14],[14,16]],9,1100));
    }

    [Fact]
    public async Task SubtitleReceiptRequiresBothUnchangedFilesAndTranscriptionCannotReplaceEdits()
    {
        string video=Path.Combine(folder.FullName,"Feature.mkv");
        File.WriteAllText(video,"video");
        string path=Path.ChangeExtension(video,"tr.srt");
        const string text="1\n00:00:01,000 --> 00:00:02,000\nHello\n\n";
        await CinemaAndSystemService.StoreSubtitleAsync(path,text,false);
        Assert.Equal(path,CinemaAndSystemService.PreferredSidecar(video,"tr"));
        Assert.Null(CinemaAndSystemService.PreferredSidecar(video,"de"));
        await Assert.ThrowsAsync<IOException>(()=>CinemaAndSystemService.SaveGeneratedSubtitleAsync(video,"tr",text+"new"));
        await CinemaAndSystemService.StoreSubtitleAsync(path,text+"edited",true);
        Assert.Equal(path+".ucc_sub_bak",CinemaAndSystemService.VerifiedSubtitleBackup(path));
        File.AppendAllText(path,"more");
        Assert.Null(CinemaAndSystemService.VerifiedSubtitleBackup(path));
        File.WriteAllText(path,text+"edited",new System.Text.UTF8Encoding(true));
        File.AppendAllText(path+".ucc_sub_bak","more");
        Assert.Null(CinemaAndSystemService.VerifiedSubtitleBackup(path));
    }

    [Theory]
    [InlineData("null",true)]
    [InlineData("2",true)]
    [InlineData("-1",false)]
    [InlineData("1.5",false)]
    [InlineData("2147483648",false)]
    [InlineData("\"2\"",false)]
    public void OptionalMediaIndexesMustBeWholeNumbers(string json,bool valid)
    {
        using var doc=JsonDocument.Parse("{\"selection\":"+json+"}");
        Assert.Equal(valid,Endpoints.LibraryAndModsEndpoints.OptionalIndex(doc.RootElement,"selection",out _));
    }

    [Fact]
    public async Task LockedReceiptHasRecoverablePendingRecordAndAutoKeepsNeutralTag()
    {
        string video=Path.Combine(folder.FullName,"Film.mkv");
        File.WriteAllText(video,"video");
        string path=await CinemaAndSystemService.SaveGeneratedSubtitleAsync(video,"auto","1\n00:00:01,000 --> 00:00:02,000\nHello\n\n");
        Assert.EndsWith(".whisper.srt",path);
        await CinemaAndSystemService.StoreSubtitleAsync(path,"second",true);
        using var held=File.Open(path+".ucc_restore",FileMode.Open,FileAccess.Read,FileShare.Read);
        await CinemaAndSystemService.StoreSubtitleAsync(path,"third",true);
        var backup=CinemaAndSystemService.VerifiedSubtitleBackup(path);
        Assert.NotNull(backup);
        Assert.Equal("second",File.ReadAllText(backup));
        Assert.Equal("third",File.ReadAllText(path));
        File.WriteAllText(Path.ChangeExtension(video,"de.dub.mka"),"audio");
        Assert.Equal("de",Assert.Single(CinemaAndSystemService.DetectFilmDubAudioFiles(video)).Lang);
    }

    [Fact]
    public void ManualDiaryWinsOverOldHistoryLedgerAndSameNameEdition()
    {
        var st=new CinemaUserState();
        var video=Path.Combine(folder.FullName,"one","Feature.mkv");
        var entry=new CinemaAndSystemService.MpcHistoryEntry(video,301000,"00:05:01",100);
        Assert.Null(CinemaAndSystemService.LookupHistoryEntry(Path.Combine(folder.FullName,"two","Feature.mkv"),
            new() { ["Feature.mkv"]=entry }));
        CinemaAndSystemService.ApplyFilmStatus(st,"x","unstarted",null,110);
        Assert.Equal(("unstarted","",false,0L),CinemaAndSystemService.DisplayProgress(st,"x",entry,"finished"));
        Assert.Equal(("in_progress","00:05:01",true,111L),CinemaAndSystemService.DisplayProgress(st,"x",entry with {LastOpenedTs=111}));
        CinemaAndSystemService.ApplyFilmStatus(st,"x","in_progress","",120);
        Assert.Equal(("in_progress","",false,120L),CinemaAndSystemService.DisplayProgress(st,"x",entry,"finished"));
        Assert.Equal(("in_progress","00:05:01",true,150L),CinemaAndSystemService.DisplayProgress(st,"x",entry with {LastOpenedTs=150}));
    }

    [Fact]
    public void MpcStartKeepsTheNewPositionWithAFixedLastOpened()
    {
        var st=new CinemaUserState();
        string file=Path.Combine(folder.FullName,"Feature.mkv");
        string key=CinemaAndSystemService.NormalizeCatalogJunctionPath(file).ToLowerInvariant();
        string id=Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        var prior=new CinemaAndSystemService.MpcHistoryEntry(file,300000,"00:05:00",142);
        CinemaAndSystemService.ApplyFilmStatus(st,id,"unstarted",null,141);
        Assert.Equal(300000,CinemaAndSystemService.ResolveBestResumeMs(file,st,history:new(){[key]=prior}));
        st.WatchStatus[id]="in_progress";
        CinemaAndSystemService.RecordStartOver(st,id,142,prior);
        Assert.Equal(0,CinemaAndSystemService.ResolveBestResumeMs(file,st,history:new(){[key]=prior}));
        var sameSession=prior with {PositionMs=65000,ResumeFormatted="00:01:05"};
        Assert.Equal(65000,CinemaAndSystemService.ResolveBestResumeMs(file,st,history:new(){[key]=sameSession}));
        Assert.Equal("00:01:05",CinemaAndSystemService.DisplayProgress(st,id,sameSession).Resume);
        CinemaAndSystemService.ApplyFilmStatus(st,id,"unstarted",null,143);
        Assert.Equal(0,CinemaAndSystemService.ResolveBestResumeMs(file,st,history:new(){[key]=sameSession}));
    }

    [Fact]
    public void FilmLedgerResetRemainsUnstartedAfterReload()
    {
        var service=new CinemaAndSystemService(new ProcessRunner(),Diary);
        Assert.True(Ok(TasteDiscoveryAndSpaceService.SaveFilmStatus(service,"id","finished")));
        Assert.True(Ok(TasteDiscoveryAndSpaceService.SaveFilmStatus(service,"id","unstarted")));
        var st=new CinemaAndSystemService(new ProcessRunner(),Diary).LoadCinemaUserState();
        Assert.Equal("unstarted",st.WatchStatus["id"]);
        Assert.Equal("unstarted",CinemaAndSystemService.DisplayProgress(st,"id",null,"finished").Status);
        Assert.DoesNotContain("id",st.Watched);
        Assert.False(Ok(TasteDiscoveryAndSpaceService.SaveFilmStatus(service,"id","unknown")));
    }

    [Fact]
    public void LegacyCreditsNeedMatchingFilmIdentity()
    {
        string key="tt1234567";
        File.WriteAllText(Path.Combine(folder.FullName,key+".json"),"""{"filmId":"older","imdbId":"tt1234567","cast":[{"name":"Sample"}]}""");
        Assert.Equal("Sample",CinemaAndSystemService.CachedPeople(folder.FullName,key,"new",key)?["cast"]?[0]?["name"]?.ToString());
        Assert.Null(CinemaAndSystemService.CachedPeople(folder.FullName,key,"older","tt9999999"));
        Assert.Null(CinemaAndSystemService.CachedPeople(folder.FullName,key,"other",null));
        File.WriteAllText(Path.Combine(folder.FullName,key+".people.json"),"""{"filmId":"new","imdbId":"tt1234567","cast":[{"name":"Latest"}]}""");
        Assert.Equal("Latest",CinemaAndSystemService.CachedPeople(folder.FullName,key,"new",key)?["cast"]?[0]?["name"]?.ToString());
    }

    [Theory]
    [InlineData("ass")]
    [InlineData("vtt")]
    public async Task RepairKeepsNonSrtAndRejectsCollidingSibling(string ext)
    {
        string video=Path.Combine(folder.FullName,"Feature.mkv");
        string source=Path.ChangeExtension(video,"de."+ext);
        string dest=Path.ChangeExtension(source,"srt");
        File.WriteAllText(video,"fixture");
        File.WriteAllText(source,"original");
        Assert.Equal(dest,CinemaAndSystemService.RepairDestination(video,source));
        await CinemaAndSystemService.StoreSubtitleAsync(dest,"new",false);
        Assert.Null(CinemaAndSystemService.RepairDestination(video,source));
        Assert.Equal(dest,CinemaAndSystemService.RepairDestination(video,dest));
        Assert.Equal("original",File.ReadAllText(source));
        Assert.Equal("new",File.ReadAllText(dest));
        string other=Path.Combine(folder.FullName,"Other.de."+ext);
        File.WriteAllText(other,"other");
        Assert.Null(CinemaAndSystemService.RepairDestination(video,other));
    }

    [Fact]
    public void ImportRecognizesAllSupportedAudioTags()
    {
        foreach(var tags in new[]{"de ger deu","en eng","tr tur","fr fre fra","es spa","it ita","pt por","ja jpn",
            "ko kor","ru rus","ar ara","nl dut nld","pl pol"})
        {
            var codes=tags.Split(' ');
            foreach(string tag in codes)
                Assert.True(CinemaAndSystemService.LanguageMatches(CinemaAndSystemService.CanonicalAudioTag(tag),codes[0]));
        }
        Assert.False(CinemaAndSystemService.LanguageMatches("ger","tr"));
    }

    [Fact]
    public void NotesOnlyUpdatesRetainProgressScoresAndLanguageChoices()
    {
        var service=new CinemaAndSystemService(new ProcessRunner(),Diary);
        Assert.True(Ok(service.SaveFilmReview("notes",null,7,9,"old","finished",null,"tr","de","en")));
        Assert.True(Ok(service.SaveFilmReview("notes",null,null,null,"new")));
        var st=service.LoadCinemaUserState();
        Assert.Equal("new",st.Notes["notes"]);
        Assert.Equal("finished",st.WatchStatus["notes"]);
        Assert.Contains("notes",st.Watched);
        Assert.Equal(7,st.WifeScores["notes"]);
        Assert.Equal(9,st.HusbandScores["notes"]);
        Assert.Equal("tr",st.AudioLangOverrides["notes"]);
        Assert.Equal("de",st.SubLangOverrides["notes"]);
        Assert.Equal("en",st.DualSubOverrides["notes"]);
        Assert.Equal("ger",CinemaAndSystemService.CanonicalAudioTag("DEU"));
        Assert.Equal("ger",CinemaAndSystemService.CanonicalAudioTag("ger"));
        Assert.Equal("tur",CinemaAndSystemService.CanonicalAudioTag("tur"));
    }

    [Fact]
    public void AmbiguousMetadataHasNoAutomaticMatch()
    {
        var film=new System.Text.Json.Nodes.JsonObject { ["title"]="愛",["year"]=2015,["imdbId"]="tt1234567" };
        var other=new System.Text.Json.Nodes.JsonObject { ["title"]="愛",["year"]=2015,["imdbId"]="tt9876543" };
        Assert.Same(film,CinemaAndSystemService.UniqueFilmMetadata([film],"愛","2015"));
        Assert.Null(CinemaAndSystemService.UniqueFilmMetadata([film,other],"愛","2015"));
        Assert.Null(CinemaAndSystemService.UniqueFilmMetadata([film],"愛",""));
    }

    [Fact]
    public async Task RepairRequiresTheReviewedVersionOfTheSelectedFile()
    {
        string renamed=Path.Combine(folder.FullName,"Movie.tur.srt");
        File.WriteAllText(renamed,"edited after selection");
        await Assert.ThrowsAsync<IOException>(()=>CinemaAndSystemService.StoreSubtitleAsync(renamed,"new",true,"stale"));
        Assert.Equal("edited after selection",File.ReadAllText(renamed));
        Assert.False(File.Exists(Path.Combine(folder.FullName,"Movie.tr.srt")));
    }

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("ucc-film-");
    [Fact]
    public void RemovalPreviewTracksExactFilesAndStopsOnSharedFolders()
    {
        string video = Path.Combine(folder.FullName,"Example.mkv");
        File.WriteAllText(video,"example");
        var first=CinemaAndSystemService.PlanRemoval(video,"fileAndSidecars");
        Assert.Single(first.Files);
        File.WriteAllText(Path.ChangeExtension(video,"en.srt"),"test");
        File.WriteAllText(Path.ChangeExtension(video,"de.dub.mka"),"test");
        File.WriteAllText(Path.ChangeExtension(video,"jpg"),"test");
        var next=CinemaAndSystemService.PlanRemoval(video,"fileAndSidecars");
        Assert.Equal(4,next.Files.Length);
        Assert.NotEqual(first.Stamp,next.Stamp);
        Assert.Single(CinemaAndSystemService.PlanRemoval(video,"fileOnly").Files);
        File.WriteAllText(Path.Combine(folder.FullName,"other.mp4"),"test");
        Assert.Throws<IOException>(()=>CinemaAndSystemService.PlanRemoval(video,"folder"));
    }

    [Fact]
    public void NewEditionCopiesHistoryWithoutChangingOriginal()
    {
        var st = new CinemaUserState();
        st.Notes["original"]="notes";
        st.HusbandScores["original"]=8;
        st.Watchlist.Add("original");
        st.SubLangOverrides["original"]="tr";
        st.ResumeAt["original"]="01:00:00";
        CinemaAndSystemService.CopyEditionState(st,"original","copy");
        Assert.Equal("notes",st.Notes["copy"]);
        Assert.Equal(8,st.HusbandScores["copy"]);
        Assert.Equal("tr",st.SubLangOverrides["copy"]);
        Assert.Contains("copy",st.Watchlist);
        Assert.Equal(st.ResumeAt["original"],st.ResumeAt["copy"]);
        st.Watched.Add("original");
        st.WatchStatus["copy"]="unstarted";
        st.ResumeAt.Remove("copy");
        CinemaAndSystemService.CopyEditionState(st,"original","copy");
        Assert.DoesNotContain("copy",st.Watched);
        Assert.False(st.ResumeAt.ContainsKey("copy"));
    }

    private string Diary => Path.Combine(folder.FullName, "state.json");
    public void Dispose() => folder.Delete(true);
    private static bool Ok(object reply) => JsonSerializer.SerializeToElement(reply).GetProperty("ok").GetBoolean();

    [Fact]
    public void StatusAndProgressAreConsistentAndSavingNotesDoesNotMoveHistory()
    {
        var st = new CinemaUserState();
        CinemaAndSystemService.ApplyFilmStatus(st,"a","in_progress","00:50:12",100);
        CinemaAndSystemService.ApplyFilmStatus(st,"a","in_progress",null,120);
        Assert.Equal(100,st.LastWatchedTs["a"]);
        Assert.Equal("00:50:12",st.ResumeAt["a"]);
        CinemaAndSystemService.ApplyFilmStatus(st,"a","finished","00:50:12",130);
        Assert.Contains("a",st.Watched);
        Assert.Equal(130,st.LastWatchedTs["a"]);
        Assert.Empty(st.ResumeAt);
        CinemaAndSystemService.ApplyFilmStatus(st,"a","unstarted","00:50:12",135);
        Assert.Empty(st.LastWatchedTs);
        Assert.Empty(st.Watched);
        Assert.Empty(st.ProgressPct);
        Assert.Empty(st.ResumeAt);
    }

    [Theory]
    [InlineData("01:00:09", true)]
    [InlineData("01:60:09", false)]
    [InlineData("bad", false)]
    [InlineData("-1:00:00", false)]
    public void ChecksPosition(string input,bool valid) =>
        Assert.Equal(valid,CinemaAndSystemService.ValidFilmPosition(input));

    [Theory]
    [InlineData("7.5",false)]
    [InlineData("0",true)]
    [InlineData("10",true)]
    [InlineData("12",false)]
    public void RejectsInvalidScoresWithoutThrowing(string input,bool valid)
    {
        using var doc = JsonDocument.Parse("{\"score\":"+input+"}");
        Assert.Equal(valid,CinemaAndSystemService.ReadFilmRating(doc.RootElement,"score",out _));
    }

    [Fact]
    public void BadStorageNeverReturnsSuccessfulReview()
    {
        var service = new CinemaAndSystemService(new ProcessRunner(),Diary);
        File.WriteAllText(Diary,"{bad");
        Assert.False(Ok(service.SaveFilmReview("test",null,null,null,"hello")));
        Assert.Equal("{bad",File.ReadAllText(Diary));
        File.WriteAllText(Diary,"{}");
        using var locked = File.Open(Diary,FileMode.Open,FileAccess.Read,FileShare.Read);
        Assert.False(Ok(service.SaveFilmReview("test",null,null,null,"hello")));
        Assert.Equal("{}",File.ReadAllText(Diary));
    }

    [Fact]
    public async Task LanguageAndDiarySavesDoNotClobberOneAnother()
    {
        var service = new CinemaAndSystemService(new ProcessRunner(),Diary);
        var results = await Task.WhenAll(
            Task.Run(()=>service.SaveFilmReview("test",null,null,9,"hello")),
            Task.Run(()=>service.SaveFilmReview("test",null,null,null,null,preferredSubLang:"tr")));
        Assert.All(results, r=>Assert.True(Ok(r)));
        var st = service.LoadCinemaUserState();
        Assert.Equal("tr",st.SubLangOverrides["test"]);
        Assert.Equal("hello",st.Notes["test"]);
        Assert.Equal(9,st.HusbandScores["test"]);
    }
}
