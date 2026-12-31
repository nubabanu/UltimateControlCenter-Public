using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public class MediaReview8Tests
{
    [Fact]
    public void SameTitleEditResolvesOnlyOneEdition()
    {
        var a=new LocalMusicTrack { Album="Collected", FilePath=@"C:\fixture\a\01.flac" };
        var b=new LocalMusicTrack { Album="Collected", FilePath=@"C:\fixture\b\01.flac" };
        var key=CollectionsAndMusicDlService.EditionKey(a.Album,a.FilePath);
        Assert.Empty(CollectionsAndMusicDlService.SelectAlbum([a,b],a.Album,""));
        Assert.Empty(CollectionsAndMusicDlService.SelectAlbum([b],a.Album,key));
        Assert.Same(a,Assert.Single(CollectionsAndMusicDlService.SelectAlbum([a,b],a.Album,key)));
        Assert.Same(b,Assert.Single(CollectionsAndMusicDlService.SelectAlbum([b],b.Album,"")));
    }

    [Fact]
    public void LateSeekDoesNotCountAsPlayback()
    {
        Assert.False(CinemaAndSystemService.MusicAdvanced(0,30,30));
        Assert.False(CinemaAndSystemService.MusicAdvanced(30,0,30));
        Assert.False(CinemaAndSystemService.MusicAdvanced(30,0,double.PositiveInfinity));
        Assert.True(CinemaAndSystemService.MusicAdvanced(30,30,30.05));
    }

    [Fact]
    public void HistoryKeepsCountAndStatusWithoutMutatingPriorSnapshot()
    {
        var old=new MusicPlayHistoryEntry { Id="local::abc",Source="local",TrackId="abc",Finished=true,PlayCount=3 };
        var newer=new MusicPlayHistoryEntry { Id="music-a",Source="local",TrackId="abc",PlayCount=2 };
        var prior=newer.Snapshot();
        List<MusicPlayHistoryEntry> history=[old,newer];
        Assert.Same(newer,QuickHubService.ResolvePlay(history,newer.Id,old.Id));
        Assert.Single(history);
        Assert.Equal(5,newer.PlayCount);
        Assert.True(newer.Finished);
        Assert.Equal(2,prior.PlayCount);
        Assert.False(prior.Finished);
        var key=old.Id;
        Assert.Same(old,QuickHubService.ResolvePlay([old],"music-a",key));
        Assert.Equal("music-a",old.Id);
    }
}
