using UltimateControlCenter.Services;
using Xunit;
namespace UltimateControlCenter.Tests;

public sealed class OverlayHudTests
{
    const string Key="game-123456789012345678901234";
    static OverlayLiveSnapshot Game()=>new() {Visible=true,IsGameActive=true,HudGameKey=Key,
        ActiveApp="Portal",LiveFps=120,SessionFrames=0,GpuHotSpot=100,CaptureState="Recording off"};

    [Fact]
    public void NormalizationProtectsColorsThresholdsAndProfileKeys()
    {
        var c=GameMetricsOverlayService.NormalizeConfig(new(){TextColor="red<C>",PanelColor="#12aa00",MarginPx=600,
            GraphCeilingMs=0,WarningFps=-1,CpuWarningC=230,StutterCountWarning=0,StutterMultiplier=double.NaN,
            GameModes=new(){[Key]="Minimal",["game.exe"]="Off"}});
        Assert.Equal("#EEF2F6",c.TextColor);
        Assert.Equal("#12AA00",c.PanelColor);
        Assert.Equal(160,c.MarginPx);
        Assert.Equal(5,c.GraphCeilingMs);
        Assert.Equal(1,c.WarningFps);
        Assert.Equal(95,c.CpuWarningC);
        Assert.Equal(1,c.StutterCountWarning);
        Assert.Equal(2.2,c.StutterMultiplier);
        Assert.Single(c.GameModes);
        c.Copy().GameModes.Clear();
        Assert.Equal("Minimal",c.EffectiveMode(Key));
        Assert.Equal("Full",c.EffectiveMode("another"));
    }

    [Fact]
    public void HideOnlyThisGameAndKeepDesktopSeparate()
    {
        var s=Game();var c=new GameOverlayConfig{GameModes=new(){[Key]="Off"}};
        Assert.False(s.ShowNative(c));
        Assert.Empty(OverlayHud.Mirror(s,c));
        s.IsGameActive=false;s.BackgroundGame="Portal";
        Assert.True(s.ShowNative(c));
        var rows=OverlayHud.Rows(s,c);
        Assert.Contains(rows,r=>r.Text.Contains("FPS paused"));
        Assert.DoesNotContain(rows,r=>r.Text.Contains("120 FPS"));
        Assert.Empty(OverlayHud.Mirror(s,c));
        c.ShowDesktop=false;
        Assert.False(s.ShowNative(c));
    }

    [Theory]
    [InlineData("Full")]
    [InlineData("Minimal")]
    [InlineData("Compact")]
    public void SensorToggleAndMissingFrameValuesAreHonoredOnBothRoutes(string mode)
    {
        var s=Game();var c=new GameOverlayConfig{Mode=mode,ShowSensors=false};
        string text=OverlayHud.Mirror(s,c);
        Assert.Contains("120 FPS",text);
        Assert.DoesNotContain("1% 0",text);
        Assert.DoesNotContain("GPU",text);
        Assert.DoesNotContain("AVG",text);
        s.LiveFps=0;s.ActiveApp="Name<C=FF0000>\n";
        text=OverlayHud.Mirror(s,c);
        Assert.DoesNotContain("0 FPS",text);
        Assert.DoesNotContain("<C=FF0000>",text);
        c.ShowSensors=true;
        Assert.Contains(OverlayHud.Rows(s,c),r=>r.Text.Contains("Hotspot") && r.Color==c.WarningColor);
    }

    [Fact]
    public void ShortRtssSlotsKeepWarningsAndFrameRateWithoutBrokenTags()
    {
        var s=Game();s.ActiveAlert="Pause and check cooling";s.GpuFanRpm=1170;
        s.TopRamStealers=[new string('x',110)];
        var full=OverlayHud.Mirror(s,new());
        Assert.True(full.Length>255);
        var shortText=OverlayHud.ShortMirror(full);
        Assert.True(shortText.Length<=255);
        Assert.Contains("Pause and check cooling",shortText);
        Assert.Contains("120 FPS",shortText);
        Assert.All(shortText.Split('\n'),line=>Assert.EndsWith("<C>",line));
    }

    [Fact]
    public void HardwareWarningsCountAsProblematicRegardlessOfScore()
    {
        var record = new GamePerfRecord { AvgFps = 100, Low1Fps = 50, WheaTotal = 1 };
        var result = GameMetricsOverlayService.DiagnoseGame(record, (false, 0, "", false, ""));
        Assert.Equal("Check hardware", result.Tier);
        Assert.True(GameMetricsOverlayService.IsProblematicTier(result.Tier));
        Assert.True(GameMetricsOverlayService.IsProblematicTier("Problematic"));
        Assert.False(GameMetricsOverlayService.IsProblematicTier("Smooth"));
        Assert.False(GameMetricsOverlayService.IsProblematicTier("Minor Dips"));
    }

    [Fact]
    public void RtssCleanupRetriesOnlyAtShutdownAndGivesUpIfStillBusy()
    {
        int checks = 0;
        bool FreeAfterTwoChecks() => ++checks > 2;
        Assert.False(GameMetricsOverlayService.WaitForRtssSlot(FreeAfterTwoChecks, shutdown: false));
        Assert.Equal(1, checks);
        Assert.True(GameMetricsOverlayService.WaitForRtssSlot(FreeAfterTwoChecks, shutdown: true));
        Assert.Equal(3, checks);
        Assert.False(GameMetricsOverlayService.WaitForRtssSlot(() => false, shutdown: true));
    }

    [Fact]
    public void RefuseUnsupportedAndOutOfBoundsSlotTables()
    {
        Assert.True(GameMetricsOverlayService.ValidOsdBounds(128,512,2,1152));
        Assert.False(GameMetricsOverlayService.ValidOsdBounds(128,512,2,1151));
        Assert.False(GameMetricsOverlayService.ValidOsdBounds(8,512,2,1152));
        Assert.False(GameMetricsOverlayService.ValidOsdBounds(128,int.MaxValue,2,ulong.MaxValue));
    }
}
