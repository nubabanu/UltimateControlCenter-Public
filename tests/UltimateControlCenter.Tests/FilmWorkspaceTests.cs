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
