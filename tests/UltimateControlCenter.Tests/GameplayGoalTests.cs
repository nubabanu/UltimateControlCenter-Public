using UltimateControlCenter.Services;
using Xunit;
namespace UltimateControlCenter.Tests;
public sealed class GameplayGoalTests
{
    [Theory]
    [InlineData(235,240,0,235)]
    [InlineData(250,239.98,0,239)]
    [InlineData(235,240,60,60)]
    [InlineData(0,240,0,0)]
    public void PreserveTargetUnlessLimitedByRefreshOrTiming(int target,double refresh,int limit,int expected) =>
        Assert.Equal(expected,CinemaAndSystemService.FileTargetFps(target,refresh,limit));

    [Fact]
    public void SharedConflictsDeferAutomaticSchedulingToCatalog()
    {
        AvGamePlan Resolve(AvProfile p)=>GameSessionOptimizer.BuildForTarget(p,Screen,false,false,true,false,false,"Half-Life",true);
        Assert.Equal("balanced",Resolve(new()).Strategy);
        Assert.Equal("responsive",Resolve(new(){Session="responsive"}).Strategy);
        Assert.Equal("responsive",Plan("Half-Life").Strategy);
    }

    [Fact]
    public void SeparateManualPriorityChangesSurviveFocusSwitches()
    {
        var overrides=new GameSessionLease.PriorityOverrides();
        var start=DateTime.UtcNow;
        overrides.Remember((11,start));
        overrides.Remember((12,start));
        Assert.False(GameSessionLease.MayBoost("responsive",System.Diagnostics.ProcessPriorityClass.Normal,(11,start),overrides.Find(11)));
        Assert.False(GameSessionLease.MayBoost("responsive",System.Diagnostics.ProcessPriorityClass.Normal,(12,start),overrides.Find(12)));
        overrides.Prune((pid,_)=>pid==11);
        Assert.Null(overrides.Find(12));
        Assert.NotNull(overrides.Find(11));
    }
    static readonly AvScreen Screen=new("Desk",240,800,true,3840,2160);
    static AvGamePlan Plan(string title,AvProfile? p=null,bool legacy=false,bool competitive=false) =>
        GameSessionOptimizer.Build(p??new(),Screen,competitive,true,true,false,legacy,title);

    [Theory]
    [InlineData("Carto","story","balanced","quality",230)]
    [InlineData("Counter-Strike 2","shooter","responsive","high_fps",230)]
    [InlineData("Lies Of P (2023)","souls","responsive","balanced",230)]
    [InlineData("ELDEN RING","souls","responsive","balanced",60)]
    [InlineData("Linelith","precision","balanced","balanced",64)]
    [InlineData("Streets.of.Rage.4.v07.Incl.ALL.DLCs","precision","balanced","balanced",60)]
    [InlineData("Atomic Heart (2023)","shooter","responsive","high_fps",230)]
    [InlineData("Gone.Home.v1","story","balanced","quality",230)]
    [InlineData("Thymesia","souls","responsive","balanced",230)]
    [InlineData("Unknown game","balanced","balanced","balanced",230)]
    public void PerTitle(string name,string style,string strategy,string quality,int cap)
    {
        var actual=Plan(name);
        Assert.Equal(style,actual.Intent!.Style);
        Assert.Equal(strategy,actual.Strategy);
        Assert.Equal(quality,actual.Intent.Goal);
        Assert.Equal(cap,actual.TargetFps);
        Assert.Equal("-screen-width 3840 -screen-height 2160",actual.UnityArguments);
    }
    [Fact]
    public void LatencyAdviceRequiresAnUnambiguousVendor()
    {
        HardwareAndTvService.AdapterState a=new("AMD Radeon RX 6950 XT","1",0), b=new("NVIDIA GeForce RTX","1",0);
        Assert.Equal("AMD Radeon Anti-Lag 2",GameIntent.LatencyOption([a,a with{Name="AMD Radeon(TM) Graphics"}]));
        Assert.Equal("NVIDIA Reflex",GameIntent.LatencyOption([b,a with{Code=22}]));
        Assert.Equal("",GameIntent.LatencyOption([a,b]));
        Assert.Equal("",GameIntent.LatencyOption([]));
        Assert.Equal("",GameIntent.LatencyOption([a with{Code=43}]));
    }
    [Fact]
    public void TagsAreHintsForFutureTitles()
    {
        Assert.True(GameIntent.TrustedTagKey("steam_1172450"));
        Assert.False(GameIntent.TrustedTagKey("steam_0"));
        Assert.False(GameIntent.TrustedTagKey("drmfree_bonfire_peaks"));
        Assert.False(GameIntent.TrustedTagKey("steam_123_ABC"));
        Assert.False(GameIntent.TrustedTagKey(Guid.NewGuid().ToString()));
        Assert.Equal("shooter",GameIntent.StyleFromTags(["FPS","Story Rich"]));
        Assert.Equal("souls",GameIntent.StyleFromTags(["story rich","Souls-like"]));
        Assert.Equal("story",GameIntent.StyleFromTags(["Visual Novel"]));
        Assert.Equal("precision",GameIntent.StyleFromTags(["Precision Platformer"]));
        Assert.Equal("",GameIntent.StyleFromTags(["Indie"]));
    }
    [Fact]
    public void ExplicitSettingsWinAndSafetyLimitsRemain()
    {
        Assert.Equal("balanced",Plan("Counter-Strike 2",new(){Quality="quality"},competitive:true).Strategy);
        Assert.Equal("responsive",Plan("Carto",new(){GameStyle="shooter"}).Strategy);
        Assert.Equal("",Plan("Carto",new(){UnityDisplay="keep"}).UnityArguments);
        Assert.Equal("",Plan("DYO",legacy:true).UnityArguments);
        Assert.Equal(60,Plan("Elden Ring",new(){TargetFps=230,GameStyle="shooter"}).TargetFps);
        Assert.Equal(50,Plan("Elden Ring",new(){TargetFps=50}).TargetFps);
        Assert.Equal(0,Plan("Thief Gold",legacy:true).TargetFps);
        Assert.Equal("off",Plan("DOOM",new(){Session="off"}).Strategy);
        Assert.False(new AvProfile{GameStyle="arbitrary"}.Valid());
        var mobile=GameSessionOptimizer.Build(new(),new("Other",144,400,false,2560,1440),false,true,true,false,false,"Carto");
        Assert.Equal("-screen-width 2560 -screen-height 1440",mobile.UnityArguments);
        Assert.Equal("-screen-width 1280",GameSessionOptimizer.AppendUnityOptions("-screen-width 1280",mobile));
    }
}
