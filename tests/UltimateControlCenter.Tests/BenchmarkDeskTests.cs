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

    [Theory]
    [InlineData(101,115)]
    [InlineData(99,0)]
    [InlineData(0,100)]
    public void HeatAlertTakesPrecedenceOverFpsAdvice(int edge,int hot)
    {
        var record=new GamePerfRecord{PeakGpuTemp=edge,PeakGpuHotSpot=hot,AvgFps=48,Low1Fps=47};
        var result=GameMetricsOverlayService.DiagnoseGame(record,(false,0,"",false,""));
        Assert.Equal("Check hardware",result.Tier);
        Assert.Contains(result.Recommendations,x=>x.Contains("Pause load tests"));
        Assert.DoesNotContain(result.Recommendations,x=>x.Contains("OC") || x.Contains("347 W"));
        Assert.DoesNotContain(result.Issues,x=>x.Contains(" 0.0 °C"));
    }

    [Fact]
    public void RecordingRequiresFreshProcessesAndAProvider()
    {
        var good = new ProcessTableSnapshot { TotalProcesses = 1, Stems = new HashSet<string>{"viewer"} };
        Assert.Contains("recording", CinemaAndSystemService.BenchmarkAvailability(false,true,good));
        Assert.Contains("provider", CinemaAndSystemService.BenchmarkAvailability(true,false,good));
        Assert.Contains("processes", CinemaAndSystemService.BenchmarkAvailability(true,true,new()));
        Assert.Contains("processes", CinemaAndSystemService.BenchmarkAvailability(true,true,new(){TotalProcesses=1}));
        Assert.Empty(CinemaAndSystemService.BenchmarkAvailability(true,true,good));
        var real = ActiveProcessSnapshotService.CaptureForLaunch();
        Assert.True(real.TotalProcesses>0);
        Assert.NotEmpty(real.Stems);
        Assert.Contains(real.PidsByStem.Values, pids => pids.Contains(Environment.ProcessId));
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
