using UltimateControlCenter.Services;
using Xunit;
namespace UltimateControlCenter.Tests;

public sealed class AvPolicyTests
{
    private static AvMedia Source(string transfer="bt709")=>new(3840,2160,transfer,"bt709","yuv420p10le","progressive",false,"24/1",[],[],"ok");
    private static readonly AvScreen Monitor=new("4K240",240,1300,true);
    [Theory]
    [InlineData("smpte2084",true,"pq","1300")]
    [InlineData("smpte2084",false,"srgb","auto")]
    [InlineData("arib-std-b67",true,"pq","1300")]
    [InlineData("bt709",true,"srgb","auto")]
    [InlineData("bt709",false,"srgb","auto")]
    public void SeparatesSourceAndSink(string transfer,bool state,string curve,string peak)
    {
        var o=CinemaAndSystemService.AvOptions(Source(transfer),Monitor with {Hdr=state},new(),null,false);
        Assert.Equal(curve,o["target-trc"]);
        Assert.Equal(peak,o["target-peak"]);
        Assert.Equal("no",o["deband"]);
        Assert.Equal("no",o["inverse-tone-mapping"]);
    }
    [Theory]
    [InlineData(1,11931)]
    [InlineData(1,-7200)]
    [InlineData(0.96,320)]
    public void LearnsSignedOffsetAndChecksSeparateCues(double factor,int delay)
    {
        var rng=new Random(200);
        long now=15000;
        long[] cues=[.. Enumerable.Range(0,800).Select(_=>now+=rng.Next(800,6500))];
        var fit=CinemaTiming.Measure(cues,cues.Select(t=>(long)Math.Round(factor*t)+delay));
        Assert.True(fit.Reliable);
        Assert.InRange(Math.Abs(fit.DelayMs-delay),0,100);
        Assert.Equal(factor,fit.Speed,5);
        Assert.Equal(fit.Samples,fit.After);
        Assert.Equal("0",CinemaAndSystemService.AvOptions(Source(),Monitor,new(),fit,false)["sub-delay"]);
        Assert.NotEqual("0",CinemaAndSystemService.AvOptions(Source(),Monitor,new(),fit,true)["sub-delay"]);
    }
    [Fact]
    public void PreservesAlignedCuesAndRejectsSparseData()
    {
        var all=Enumerable.Range(1,400).Select(n=>n*3700L).ToList();
        Assert.False(CinemaTiming.Measure(all,all).Reliable);
        Assert.False(CinemaTiming.Measure(all,[900L]).Reliable);
        Assert.False(new AvProfile{Speed=2}.Valid());
        Assert.False(new AvProfile{Peak=-1}.Valid());
        Assert.False(new AvProfile{Layout="other"}.Valid());
        var opt=CinemaAndSystemService.AvOptions(Source(),Monitor,new(){Timing="manual",DelayMs=150,Speed=.96,AudioMs=100},null,false,-50,-200);
        Assert.Equal("0.1",opt["sub-delay"]);
        Assert.Equal("-0.1",opt["audio-delay"]);
        Assert.Equal("0.96",opt["sub-speed"]);
    }
    [Theory]
    [InlineData("TV",120,"TV120",116)]
    [InlineData("Desk",480,"FHD480",460)]
    [InlineData("Desk",240,"4K240",230)]
    public void ModeAndBudget(string detected,int hz,string mode,int limit)
    {
        Assert.Equal(mode,CinemaAndSystemService.ScreenMode(detected,hz));
        Assert.Equal(limit,CinemaAndSystemService.SuggestedCap(mode));
    }
}
