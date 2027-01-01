using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class BenchmarkDeskTests
{
    [Theory]
    [InlineData(0,40,42,0,false)]
    [InlineData(7499,40,42,0,false)]
    [InlineData(10001,40,42,0,false)]
    [InlineData(10000,null,42,0,false)]
    [InlineData(10000,40,null,0,false)]
    [InlineData(10000,40,42,1,false)]
    [InlineData(10000,81,85,0,false)]
    [InlineData(10000,75,90,0,false)]
    [InlineData(10000,101,115,0,false)]
    [InlineData(7500,45,51,null,true)]
    public void FreshReadingsRequired(long tick,int? edge,int? hotspot,int? whea,bool allow)
    {
        var live=new OverlayLiveSnapshot { SampledAtTick=tick,GpuTemp=edge,GpuHotSpot=hotspot,WheaErrors=whea };
        Assert.Equal(allow,CinemaAndSystemService.BenchmarkBlock(live,10000,true,false,false,false)=="");
    }

    [Fact]
    public void BlockBusyProtectedAndIncidentStarts()
    {
        var s=new OverlayLiveSnapshot { SampledAtTick=9000,GpuTemp=40,GpuHotSpot=45 };
        string Check(bool valid=true,bool incident=false,bool protect=false,bool busy=false)=>
            CinemaAndSystemService.BenchmarkBlock(s,10000,valid,incident,protect,busy);
        Assert.Empty(Check());
        Assert.NotEmpty(Check(valid:false));
        Assert.NotEmpty(Check(incident:true));
        Assert.NotEmpty(Check(protect:true));
        Assert.NotEmpty(Check(busy:true));
        s.BackgroundGame="game.exe";
        Assert.NotEmpty(Check());
        s.BackgroundGame="";
        s.IsGameActive=true;
        Assert.NotEmpty(Check());
    }
}
