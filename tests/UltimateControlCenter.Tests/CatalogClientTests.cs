using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class CatalogClientTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ucc-catalog-").FullName;

    private string Add(string relative, int length = 1)
    {
        string path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[length]);
        return path;
    }

    [Theory]
    [InlineData(@"game\bin\win64", "cs2.exe", "VConsole2.exe")]
    [InlineData("", "hl.exe", "hlds.exe")]
    [InlineData("", "lotrbfme.exe", "WorldBuilder.exe")]
    [InlineData("Red Dead Redemption", "RDR.exe", "PlayRDR.exe")]
    public void ClientBeatsToolsAndLaunchers(string folder, string client, string companion)
    {
        var path = Add(Path.Combine(folder, client));
        Add(Path.Combine(folder, companion), 1000);
        Add(@"Redistributables\Rockstar-Games-Launcher.exe", 2000);
        Add("misc.exe", 900);
        Assert.Equal((path, false), HydraParityService.DetectPrimaryGameExecutable(root));
        Assert.False(HydraParityService.IsSecondaryOrHelperExecutable(path));
    }

    [Fact]
    public void SetupOnlyIsNotPlayableAndDoesNotMaskInstalledGame()
    {
        string setup = Add("Setup_Base_Game.exe", 500);
        Assert.True(HydraParityService.IsSecondaryOrHelperExecutable(setup));
        Assert.Equal((setup, true), HydraParityService.DetectPrimaryGameExecutable(root));
        Assert.False(HydraParityService.IsHealthyPlayableInstall(root, setup));
        string game = Add("Game.exe");
        Assert.Equal((game, false), HydraParityService.DetectPrimaryGameExecutable(root));
    }

    [Theory]
    [InlineData("hlds.exe")]
    [InlineData("VConsole2.exe")]
    [InlineData("worldbuilder.exe")]
    [InlineData("Rockstar-Games-Launcher.exe")]
    public void ToolAloneIsNotAGame(string tool)
    {
        Assert.True(HydraParityService.IsSecondaryOrHelperExecutable(Add(tool)));
        Assert.Equal(("", false), HydraParityService.DetectPrimaryGameExecutable(root));
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("old")]
    [InlineData("_backup")]
    public void BackupWithToolCannotReplaceInstalledClient(string folder)
    {
        string installed=Add("hl.exe",8192);
        Add(Path.Combine(folder,"hl.exe"),4096);
        Add(Path.Combine(folder,"hlds.exe"));
        Assert.Equal((installed,false),HydraParityService.DetectPrimaryGameExecutable(root));
    }

    public void Dispose() => Directory.Delete(root, true);
}
