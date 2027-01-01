using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;
using static UltimateControlCenter.Services.GamesCoopAndOverlaysService;

namespace UltimateControlCenter.Tests;

public sealed class SteamUnityDisplayTests
{
    [Fact]
    public void VerifySteamOptionsAreAbsentRatherThanUnreadable()
    {
        var path=Path.GetTempFileName();
        try
        {
            string vdf="\"apps\"\n{\n\"123\"\n{\n\"LaunchOptions\" \"-screen-width 1280\"\n}\n}";
            File.WriteAllText(path,vdf);
            Assert.False(SteamOptionsClear(path,"123"));
            Assert.True(SteamOptionsClear(path,"456"));
            using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                Assert.False(SteamOptionsClear(path,"456"));
            File.WriteAllText(path,vdf[..^1]);
            Assert.False(SteamOptionsClear(path,"456"));
        }
        finally { File.Delete(path); }
        Assert.False(SteamOptionsClear(path,"456"));
    }

    [Fact]
    public void DirectCrtHonorsDisplayChoiceAndVulkanPreservesItsArguments()
    {
        Assert.True(UseDisplayPlan("launchCrt480",true,"Direct"));
        Assert.False(UseDisplayPlan("launchVulkan",true,"Direct"));
        Assert.False(UseDisplayPlan("launchCrt480",false,"Steam"));
    }
    private const string Root = @"C:\Games\Demo";
    private const string Target = Root + @"\Demo.exe";
    private const string Client = @"C:\Steam Client\steam.exe";
    private const string Size = "-screen-width 3840 -screen-height 2160";
    private static readonly SteamAppStats Installed = new("123", "Demo", Root, @"C:\Games", 0, 4,
        0, 0, 0, 0, "", false, []);

    private static JsonObject Card() => new()
    {
        ["id"]="demo", ["name"]="Demo", ["dir"]=Root, ["exe"]=Target, ["source"]="Steam",
        ["isInstalled"]=true, ["verifiedSteamInstall"]=true, ["steamAppId"]="123", ["steamLaunchOptions"]=""
    };

    private static bool Eligible(JsonObject? card=null, GameOverrideRecord? overrides=null,
        string args="", SteamAppStats? install=null) =>
        SteamDisplayEligible(card??Card(), "demo", "123", Target, overrides, args, install??Installed);

    [Theory]
    [InlineData(Size)]
    [InlineData("-screen-width 1920 -screen-height 1080")]
    [InlineData("-screen-fullscreen 1 -window-mode borderless")]
    public void SeparateClientArgumentsWithoutShellOrPersistentChanges(string recipe)
    {
        var start=SteamDisplayRequest(Client, (true,"Valve Corp."), "123",recipe);
        Assert.NotNull(start);
        Assert.Equal(Client,start.FileName);
        Assert.Equal(@"C:\Steam Client",start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.Empty(start.Arguments);
        Assert.Equal("-applaunch 123 "+recipe,string.Join(" ",start.ArgumentList));
    }

    [Fact]
    public void RequireCorrectInstalledImageAndUnmodifiedLaunchOptions()
    {
        Assert.True(Eligible());
        Assert.False(Eligible(install:Installed with {InstallDir=@"C:\Games\Other"}));
        Assert.False(Eligible(install:Installed with {AppId="124"}));
        Assert.False(Eligible(install:Installed with {StateFlags=0}));
        Assert.False(Eligible(install:Installed with {LaunchOptions="-novid"}));
        Assert.False(Eligible(args:"-window-mode exclusive"));
        Assert.False(Eligible(overrides:new() { LaunchArgs="-popupwindow" }));
        Assert.False(Eligible(overrides:new() { CustomExe=Target }));
        Assert.False(Eligible(overrides:new() { CustomDir=Root }));
        Assert.False(Eligible(overrides:new() { WorkingDir=Root }));
        Assert.False(Eligible(overrides:new() { CustomSource="PC" }));
        Assert.True(Eligible(overrides:new() { CustomTitle="Personal title" }));
        var card=Card();
        card["steamLaunchOptions"]="-screen-width 1440";
        Assert.False(Eligible(card));
        card=Card();
        card["source"]="PC";
        Assert.False(Eligible(card));
        card=Card();
        card["exe"]=@"C:\Games\Demo2\Demo.exe";
        Assert.False(SteamDisplayEligible(card,"demo","123",card["exe"]!.ToString(),null,"",Installed));
    }

    [Theory]
    [InlineData("isInstalled",false)]
    [InlineData("verifiedSteamInstall",false)]
    [InlineData("isCustomGame",true)]
    [InlineData("isEmulatorRom",true)]
    [InlineData("steamDisplayProtected",true)]
    public void RespectCatalogGuardrails(string field,bool value)
    {
        var card=Card();
        card[field]=value;
        Assert.False(Eligible(card));
    }

    [Fact]
    public void PreservePlaybookRestrictionsAndArguments()
    {
        Assert.False(KeepSteamProfileDefaults(new JsonObject
            { ["antiCheat"]=new JsonArray(), ["flags"]=new JsonObject { ["excluded"]=false }}));
        Assert.True(KeepSteamProfileDefaults(new JsonObject { ["antiCheat"]=new JsonArray("EasyAntiCheat") }));
        Assert.True(KeepSteamProfileDefaults(new JsonObject { ["onlineRanked"]="ranked" }));
        Assert.True(KeepSteamProfileDefaults(new JsonObject { ["exeArgs"]="-popupwindow" }));
        foreach (var flag in new[]{"excluded","antiCheat","onlineRanked","pcgw.anticheat","pcgw.onlineOnly"})
            Assert.True(KeepSteamProfileDefaults(new JsonObject { ["flags"]=new JsonObject { [flag]=true } }));
    }

    [Fact]
    public void RequireSignedValveSteamClient()
    {
        Assert.Null(SteamDisplayRequest(Client,(false,"Valve Corp."),"123",Size));
        Assert.Null(SteamDisplayRequest(Client,(true,"Other Corp."),"123",Size));
        Assert.Null(SteamDisplayRequest("steam.exe",(true,"Valve Corp."),"123",Size));
        Assert.Null(SteamDisplayRequest(@"\\network\launch\steam.exe",(true,"Valve Corp."),"123",Size));
        Assert.Null(SteamDisplayRequest(@"C:\Games\Other.exe",(true,"Valve Corp."),"123",Size));
    }

    [Theory]
    [InlineData("123","")]
    [InlineData("0",Size)]
    [InlineData("123 -other",Size)]
    [InlineData("4294967296",Size)]
    [InlineData("123","-screen-width 1920")]
    [InlineData("123","-screen-width 0 -screen-height 1080")]
    [InlineData("123","-screen-fullscreen 0 -screen-fullscreen 1")]
    [InlineData("123","-window-mode bordered")]
    [InlineData("123","-screen-width 1920 -screen-height 1080 -other")]
    public void RejectUnsupportedSteamParameters(string appId,string recipe) =>
        Assert.Null(SteamDisplayRequest(Client,(true,"Valve Corp."),appId,recipe));
}
