using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class CatalogUtilityTests
{
    [Theory]
    [InlineData(@"C:\NucleusApp\NucleusCoop.exe", true)]
    [InlineData(@"D:\Games\Lossless Scaling\LOSSLESSSCALING.EXE", true)]
    [InlineData(@"C:\Tools\SplitCalculator.exe", true)]
    [InlineData(@"C:\Source SDK Base 2007\srcds.exe", true)]
    [InlineData(@"C:\Source SDK Base 2007\hl2.exe", false)]
    [InlineData(@"C:\NucleusCoop\Games\Game.exe", false)]
    [InlineData(@"D:\Games\MyLosslessScaling.exe", false)]
    [InlineData(@"C:\Games\Everything\Everything.exe", false)]
    [InlineData(null, false)]
    public void FilterByExecutableInsteadOfFolderOrTitle(string? executable, bool filtered)
    {
        var card = new JsonObject { ["isInstalled"] = true, ["exe"] = executable };
        Assert.Equal(filtered, GamesCoopAndOverlaysService.IsDiscoveredUtility(card));
    }

    [Theory]
    [InlineData("isCustomGame", true)]
    [InlineData("isEmulatorRom", true)]
    [InlineData("isInstalled", false)]
    public void PreserveExplicitAndCloudCards(string key, bool value)
    {
        var card = new JsonObject { ["isInstalled"] = true, ["exe"] = @"C:\Tools\NucleusCoop.exe" };
        card[key] = value;
        Assert.False(GamesCoopAndOverlaysService.IsDiscoveredUtility(card));
    }

    [Theory]
    [InlineData(@"HobLauncher.exe", "HOB.exe")]
    [InlineData(@"SMF\Mod Manager\Mod Manager.exe", @"Retail\HITMAN3.exe")]
    [InlineData(@"Gold\Language.exe", @"Gold\GameData\sweaw.exe")]
    [InlineData(@"Game\Support\LOTR The Return of the King tm_EZ.exe", @"Game\ROTK.exe")]
    public void ResolveInstalledClientForStaleRenderHintOrScan(string helper, string client)
    {
        var root = Directory.CreateTempSubdirectory("ucc-paired-");
        try
        {
            string tool = Path.Combine(root.FullName, helper);
            string game = Path.Combine(root.FullName, client);
            Directory.CreateDirectory(Path.GetDirectoryName(tool)!);
            File.WriteAllBytes(tool, new byte[8192]);
            Assert.Equal(tool, HydraParityService.PreferPairedClient(root.FullName, tool));
            Directory.CreateDirectory(Path.GetDirectoryName(game)!);
            File.WriteAllBytes(game, new byte[4096]);
            Assert.Equal(game, HydraParityService.PreferPairedClient(root.FullName, tool));
            Assert.Equal((game, false), HydraParityService.DetectPrimaryGameExecutable(root.FullName));
            if (client.EndsWith("HITMAN3.exe", StringComparison.Ordinal))
                Assert.Equal(tool, HydraParityService.PreferPairedClient(Path.GetDirectoryName(tool)!, tool));
        }
        finally { root.Delete(true); }
    }
}
