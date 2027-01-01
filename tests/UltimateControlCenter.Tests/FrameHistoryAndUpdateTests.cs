using UltimateControlCenter.Services;
using Xunit;
namespace UltimateControlCenter.Tests;
public class FrameHistoryAndUpdateTests
{
    [Fact]
    public void RetainEarlyStuttersBeyondLiveRing()
    {
        var f=new SessionFrames();
        f.Add(120);
        for(int i=1;i<100000;i++)f.Add(5);
        var r=f.Read();
        Assert.Equal(100000,f.Count);
        Assert.Equal(1,r.stutters);
        Assert.Equal(500.115,f.Seconds,3);
        Assert.Equal(5,r.p99Ms);
        Assert.True(r.low01Fps<r.low1Fps && r.low1Fps<r.avgFps);
        Assert.Equal(0,f.Read(150).stutters);
        f.Clear();
        foreach(var n in new[]{double.NaN,double.NegativeInfinity,0,2000,-10})f.Add(n);
        Assert.Equal(0,f.Count);
    }
    [Fact]
    public void RatesAndLowTailsMatchReference()
    {
        var f=new SessionFrames();
        for(int i=0;i<1000;i++)f.Add(i<990?10:i<999?30:80);
        var r=f.Read();
        Assert.Equal(12.5,r.low01Fps);
        Assert.Equal(28.6,r.low1Fps);
        Assert.Equal(10,r.stutters);
        Assert.Equal(10,r.p99Ms);
        Assert.Equal(30,r.p999);
    }
    [Fact]
    public void UnknownAndChangedDisplaysCannotClaimImprovement()
    {
        GamePerfSession S()=>new(){DurationSec=20,SampleSeconds=19,GameKey="test",OutputMode="4K240",WindowSize="3840 × 2160",AvgFps=120,Low1Fps=108,CaptureBackend="RTSS"};
        var a=S();var b=S();
        var report=GameRunReport.Describe(b,a);
        Assert.Equal(90,report.PacingScore);
        Assert.Equal(0d,report.FpsChange);
        b.OutputMode=GameMetricsOverlayService.MergeReading(b.OutputMode,"1080p");
        Assert.Null(GameRunReport.Describe(b,a).LowChange);
        b.SampleSeconds=2;
        Assert.Null(GameRunReport.Describe(b,a).PacingScore);
        Assert.False(GameMetricsOverlayService.IsGameExe("ChatGPT Installer.exe"));
        Assert.False(GameMetricsOverlayService.IsGameExe("DisplayWidgetCenter.exe"));
        Assert.True(GameMetricsOverlayService.IsGameExe("fury.exe"));
    }
    [Fact]
    public void HighHotspotOverridesPacingEvenWhenCaptureIsPartial()
    {
        var s=new GamePerfSession{PeakGpuHotSpot=114,DurationSec=25,SampleSeconds=25,Low1Fps=108,AvgFps=120};
        Assert.Equal("GPU hotspot warning",GameRunReport.Describe(s,null,150).Assessment);
        s.PeakGpuHotSpot=85;
        Assert.Equal("Steady sample",GameRunReport.Describe(s,null).Assessment);
        s.SampleSeconds=2;
        Assert.Equal("GPU hotspot warning",GameRunReport.Describe(s,null,85).Assessment);
        s.PeakGpuHotSpot=0;
        Assert.Equal("Partial sample",GameRunReport.Describe(s,null).Assessment);
    }
    [Fact]
    public void KeepOneHudAndLabelAmdChipPower()
    {
        var s=new OverlayLiveSnapshot{Visible=true,AdlConnected=true,GpuTemp=98,GpuHotSpot=110,GpuPower=289,GpuPowerSource="AMD ASIC"};
        var cfg=new GameOverlayConfig();
        Assert.Equal("GPU Edge 98C  Hotspot 110C  Chip 289W",s.GpuSensorText());
        Assert.True(s.ShowNative(cfg));
        s.RtssMirrored=true;
        Assert.False(s.ShowNative(cfg));
        cfg.ShowBothOverlays=true;
        Assert.True(s.ShowNative(cfg));
        s.Visible=false;
        Assert.False(s.ShowNative(cfg));
        s.GpuPower=null;
        Assert.DoesNotContain("W",s.GpuSensorText());
    }
    [Fact]
    public void FallbackRequiresForegroundAndPermission()
    {
        Assert.True(GameMetricsOverlayService.NeedsFallback(true,false,false,34));
        Assert.False(GameMetricsOverlayService.NeedsFallback(true,false,true,34));
        Assert.False(GameMetricsOverlayService.NeedsFallback(true,false,false,0));
        Assert.False(GameMetricsOverlayService.NeedsFallback(false,false,false,34));
        Assert.True(GameMetricsOverlayService.NeedsFallback(false,true,false,34));
    }
    [Fact]
    public void SeparateNoCheckUnverifiedAndActualMatch()
    {
        var result=new CachedUpstreamCheckResult{TargetStamp="abc",UpdateConfidence="up-to-date"};
        string State(string channel,string stamp="abc",bool offer=false)=>UniversalGameUpdaterService.Coverage(channel,false,stamp,true,offer,result);
        Assert.Equal("Manifest only",State("Steam"));
        Assert.Equal("Check launcher",State("Steam",offer:true));
        Assert.Equal("Matched at check",State("GOG"));
        Assert.Equal("Verify installation",State("Epic",""));
        Assert.Equal("Unchecked",State("DRM-Free","old"));
        result.UpdateConfidence="unknown";
        Assert.Equal("Inconclusive",State("GOG"));
        Assert.Equal("Review offer",State("Epic",offer:true));
        Assert.Equal("Check launcher",UniversalGameUpdaterService.Coverage("Ubisoft",false,"x",false,false,null));
    }
}
