using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;
using static UltimateControlCenter.Services.GamesCoopAndOverlaysService;

namespace UltimateControlCenter.Tests;

public sealed class GameDisplayLaunchTests
{
    private static AvScreen Screen(int w=3440,int h=1440) => new("Other",165,350,false,w,h);

    [Theory]
    [InlineData(GameDisplayLaunch.Unity,"-screen-width 3440 -screen-height 1440")]
    [InlineData(GameDisplayLaunch.GoldSrc,"-w 3440 -h 1440")]
    [InlineData(GameDisplayLaunch.Source,"-w 3440 -h 1440")]
    [InlineData(GameDisplayLaunch.Unreal,"-ResX=3440 -ResY=1440")]
    public void NativeSizeUsesCurrentPanelAndExactSteamTokens(string engine,string expected)
    {
        var plan=GameDisplayLaunch.Compose(engine,Screen(),new(),false);
        Assert.True(plan.Ready);
        Assert.Equal(expected,plan.Arguments);
        var request=SteamDisplayRequest(@"C:\Steam\steam.exe",(true,"Valve Corp."),"70",plan.Arguments);
        Assert.NotNull(request);
        Assert.False(request.UseShellExecute);
        Assert.Equal("-applaunch 70 "+expected,string.Join(' ',request.ArgumentList));
        var fullHd=GameDisplayLaunch.Compose(engine,Screen(3840,2160),new(){UnityDisplay="1080p"},false);
        Assert.Contains("1920",fullHd.Arguments);
        Assert.Contains("1080",fullHd.Arguments);
        Assert.False(GameDisplayLaunch.Compose(engine,Screen(1366,768),new(){UnityDisplay="1080p"},false).Ready);
        Assert.False(GameDisplayLaunch.Compose(engine,Screen(),new(){UnityDisplay="keep"},false).Ready);
        Assert.False(GameDisplayLaunch.Compose(engine,Screen(),new(){Session="off"},false).Ready);
        Assert.False(GameDisplayLaunch.Compose(engine,Screen(0,0),new(),false).Ready);
    }

    [Fact]
    public void UnsupportedOrAmbiguousModesDoNotProduceFallbackFlags()
    {
        Assert.False(GameDisplayLaunch.Compose(GameDisplayLaunch.Unknown,Screen(),new(),false).Ready);
        Assert.False(GameDisplayLaunch.Compose("unreal2",Screen(),new(),false).Ready);
        Assert.False(GameDisplayLaunch.Compose("source2",Screen(),new(),false).Ready);
        Assert.False(GameDisplayLaunch.Compose(GameDisplayLaunch.Unity,Screen(),new(),true).Ready);
        Assert.False(GameDisplayLaunch.Compose(GameDisplayLaunch.Source,Screen(),new(){UnityDisplay="borderless"},false).Ready);
        Assert.True(GameDisplayLaunch.Compose(GameDisplayLaunch.Unity,Screen(),new(){UnityDisplay="desktop"},true).Ready);
        Assert.True(GameDisplayLaunch.Compose(GameDisplayLaunch.GoldSrc,Screen(),new(),true).Ready);
        Assert.True(GameDisplayLaunch.Compose(GameDisplayLaunch.Unity,Screen(),new(){UnityDisplay="borderless"},false).Ready);
    }

    [Theory]
    [InlineData("-ResX=1920 -ResY=1080 -fullscreen")]
    [InlineData("-ResX=3840 -h 2160")]
    [InlineData("-ResX=0 -ResY=1080")]
    [InlineData("-w 1920 -h 1080\n")]
    [InlineData("-w 1920 -h 1080 -w 3840")]
    [InlineData("-w 1280 -h 720 -novid")]
    [InlineData("-w 0001 -h 720")]
    public void NeverPassArbitraryOrMixedArguments(string flags)
    {
        Assert.False(GameDisplayLaunch.ValidArguments(flags));
        Assert.Null(SteamDisplayRequest(@"C:\Steam\steam.exe",(true,"Valve Corp."),"70",flags));
    }

    [Fact]
    public void KeepExistingDirectOverridesAndProtectedProfiles()
    {
        Assert.True(ExplicitLaunchSettings(null,"-w 1280 -h 720",""));
        Assert.True(ExplicitLaunchSettings(null,"",@"C:\Custom"));
        Assert.True(ExplicitLaunchSettings(new(){CustomExe="Alternate.exe"},"",""));
        Assert.True(ExplicitLaunchSettings(new(){CustomDir="Game"},"",""));
        Assert.True(ExplicitLaunchSettings(new(){LaunchArgs="-novid"},"",""));
        Assert.True(ExplicitLaunchSettings(new(){WorkingDir="Game"},"",""));
        Assert.False(ExplicitLaunchSettings(new(){CustomTitle="Alternate name"},"",""));
        var game=new JsonObject {["source"]="GOG",["isInstalled"]=true};
        Assert.Null(GameDisplayLaunch.CatalogRestriction(game));
        game["steamDisplayProtected"]=true;
        Assert.NotNull(GameDisplayLaunch.CatalogRestriction(game));
        game["steamDisplayProtected"]=false;
        game["isCustomGame"]=true;
        Assert.NotNull(GameDisplayLaunch.CatalogRestriction(game));
        game["isCustomGame"]=false;
        game["source"]="Steam";
        Assert.NotNull(GameDisplayLaunch.CatalogRestriction(game));
        game["verifiedSteamInstall"]=true;
        game["steamLaunchOptions"]="-windowed";
        Assert.NotNull(GameDisplayLaunch.CatalogRestriction(game));
    }

    [Theory]
    [InlineData("goldsrc","70","hl.exe","hw.dll",@"valve\liblist.gam",GameDisplayLaunch.GoldSrc)]
    [InlineData("source","362890","bms.exe",@"bin\engine.dll",@"bms\gameinfo.txt",GameDisplayLaunch.Source)]
    [InlineData("source","380","hl2.exe",@"bin\engine.dll",@"hl2\gameinfo.txt",GameDisplayLaunch.Source)]
    public void ValveClientsRequireManifestAndRuntimeEvidence(string family,string app,string binary,
        string runtime,string evidence,string expected)
    {
        using var fixture=new Install();
        var game=new JsonObject { ["engine"]=family, ["steamAppId"]=app, ["verifiedSteamInstall"]=true };
        string file=fixture.Add(binary);
        fixture.Add(runtime);
        Assert.Equal(GameDisplayLaunch.Unknown,GameDisplayLaunch.Identify(game,file,fixture.Root));
        fixture.Add(evidence);
        Assert.Equal(expected,GameDisplayLaunch.Identify(game,file,fixture.Root));
        game["verifiedSteamInstall"]=false;
        Assert.Equal(GameDisplayLaunch.Unknown,GameDisplayLaunch.Identify(game,file,fixture.Root));
        game["verifiedSteamInstall"]=true;
        game["steamAppId"]="730";
        Assert.Equal(GameDisplayLaunch.Unknown,GameDisplayLaunch.Identify(game,file,fixture.Root));
    }

    [Fact]
    public void RequirePackagedUnrealLayoutAndMatchingEngine()
    {
        using var fixture=new Install();
        var game=new JsonObject { ["engine"]="unreal", ["source"]="GOG", ["isInstalled"]=true };
        string file=fixture.Add(@"Project\Binaries\Win64\Project-Win64-Shipping.exe");
        fixture.Add(@"Project\Content\Paks\test.pak");
        Assert.Equal(GameDisplayLaunch.Unknown,GameDisplayLaunch.Identify(game,file,fixture.Root));
        fixture.Add(@"Engine\Build\Build.version");
        Assert.Equal(GameDisplayLaunch.Unreal,GameDisplayLaunch.Identify(game,file,fixture.Root));
        game["engine"]="unreal3";
        Assert.Equal(GameDisplayLaunch.Unknown,GameDisplayLaunch.Identify(game,file,fixture.Root));
    }

    private sealed class Install : IDisposable
    {
        public readonly string Root=Directory.CreateTempSubdirectory("ucc-resolution-").FullName;
        public string Add(string relative)
        {
            string path=Path.Combine(Root,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,[]);
            return path;
        }
        public void Dispose()=>Directory.Delete(Root,true);
    }
}
