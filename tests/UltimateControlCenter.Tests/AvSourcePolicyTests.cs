using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AvSourcePolicyTests
{
    private static AvMedia Untagged(int w,int h)=>
        new(w,h,"unknown","unknown","yuv420p10le","progressive",false,"24000/1001",[],[],"metadata");
    [Theory]
    [InlineData(1920,800,"bt.709","bt.709")]
    [InlineData(1280,544,"bt.709","bt.709")]
    [InlineData(720,576,"bt.601","bt.601-625")]
    [InlineData(720,480,"bt.601","bt.601-525")]
    public void MissingTransferUsesSdrEstimate(int width,int height,string matrix,string primaries)
    {
        var signal=CinemaAndSystemService.ResolveSignal(Untagged(width,height),new());
        Assert.Equal(matrix,signal.Matrix);
        Assert.Equal(primaries,signal.Primaries);
        Assert.Equal("bt.1886",signal.Curve);
        Assert.DoesNotContain("colorlevels",signal.Filter);
        Assert.Contains("estimate",signal.Evidence);
    }
    [Fact]
    public void PreservesPartialTagsWideGamutAndExplicitManualSettings()
    {
        var media=Untagged(1920,1080) with {Matrix="bt709",Primaries="bt709",Range="tv"};
        var guessed=CinemaAndSystemService.ResolveSignal(media,new());
        Assert.Equal("@ucc-input:format=gamma=bt.1886",guessed.Filter);
        Assert.Empty(CinemaAndSystemService.ResolveSignal(media with {Transfer="bt709"},new()).Filter);
        Assert.Empty(CinemaAndSystemService.ResolveSignal(media with {Primaries="bt2020"},new()).Filter);
        Assert.Empty(CinemaAndSystemService.ResolveSignal(media,new(){Picture="player"}).Filter);
        var wide=media with {Primaries="bt2020"};
        var opts=CinemaAndSystemService.AvOptions(wide,new("4K240",240,1300,true),new(){InputRange="limited"},null,false);
        Assert.Equal("auto",opts["target-trc"]);
        Assert.Equal("bt.709",CinemaAndSystemService.ResolveSignal(media,new(){InputCurve="pq"}).Matrix);
        var forced=CinemaAndSystemService.ResolveSignal(media,new(){InputMatrix="bt.601",InputCurve="srgb",InputRange="full"});
        Assert.Contains("colorlevels=full",forced.Filter);
        Assert.Contains("colormatrix=bt.601",forced.Filter);
        Assert.False(new AvProfile{InputRange="full:bad"}.Valid());
    }
    [Theory]
    [InlineData("4K240",240,230)]
    [InlineData("FHD480",480,460)]
    [InlineData("TV120",120,116)]
    [InlineData("4K240",120,116)]
    [InlineData("4K240",144,138)]
    [InlineData("TV120",60,57)]
    public void SessionRespectsHooksAndExclusions(string mode,int hz,int cap)
    {
        var profile=new AvProfile{PaceSession=true,UnityDisplay="desktop"};
        var screen=new AvScreen(mode,hz,800,true);
        var plan=GameSessionOptimizer.Build(profile,screen,true,true,true,true,false);
        Assert.Equal(cap,GameSessionOptimizer.SuggestedCap(screen.Hz));
        Assert.Equal(cap,plan.TargetFps);
        Assert.Equal("hook-disabled",plan.Pacing);
        Assert.Equal("responsive",plan.Strategy);
        Assert.Contains(hz==480?"1920":"3840",plan.UnityArguments);
        Assert.Equal("-screen-width 1280",GameSessionOptimizer.AppendUnityOptions("-screen-width 1280",plan));
        var skipped=GameSessionOptimizer.Build(profile,screen,true,true,false,false,false);
        Assert.False(skipped.Allowed);
        Assert.Equal("",skipped.UnityArguments);
        Assert.Equal("off",skipped.Pacing);
        Assert.Equal("legacy-keep",GameSessionOptimizer.Build(profile,screen,false,false,true,false,true).Pacing);
        Assert.False(new AvProfile{Session="realtime"}.Valid());
    }
    [Fact]
    public void BlocksBrokenHeaderButLeavesFileIntact()
    {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".mkv");
        try
        {
            File.WriteAllBytes(path,new byte[8192]);
            Assert.True(CinemaAndSystemService.EmptyMatroskaHeader(path));
            Assert.Equal(8192,new FileInfo(path).Length);
            File.WriteAllBytes(path,[0x1a,0x45,0xdf,0xa3]);
            Assert.False(CinemaAndSystemService.EmptyMatroskaHeader(path));
        }
        finally{File.Delete(path);}
    }
    [Fact]
    public void RejectsNestedPublisherAndProductPaths()
    {
        Assert.True(UnityResolution.SafeName("Sample Game"));
        Assert.False(UnityResolution.SafeName(".."));
        Assert.False(UnityResolution.SafeName(@"App\Other"));
        Assert.False(UnityResolution.SafeName("/"));
    }
}
