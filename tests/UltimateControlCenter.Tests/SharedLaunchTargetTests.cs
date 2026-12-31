using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class SharedLaunchTargetTests
{
    private static JsonObject Card(string id, string name, string exe, string args = "") => new()
    {
        ["id"] = id, ["name"] = name, ["exe"] = exe, ["isInstalled"] = true, ["exeArgs"] = args
    };

    [Fact]
    public void SameExecutableInNestedFoldersPreservesRecordsAndUnionsSessions()
    {
        var exe = Path.GetFullPath("vault/game/bin/title.exe");
        var first = Card("profile","Title",exe);
        first["profileFile"] = "card.json";
        var second = Card("scan","Title (2023)",exe.ToUpperInvariant());
        var cards = new[] { second, first };
        PlayniteParityService.DescribeTargets(cards, [
            new() { GameId = "scan", StartTs = 10, EndTs = 70 },
            new() { GameId = "profile", StartTs = 12, EndTs = 80 },
            new() { GameId = "profile", StartTs = 95, EndTs = 100 },
            new() { GameId = "other", StartTs = 1, EndTs = 100 }
        ]);
        Assert.Equal("profile",second["sharedTargetId"]!.ToString());
        Assert.Equal(75L,first["sharedSeconds"]!.GetValue<long>());
        Assert.Equal(2,first["sharedPlayCount"]!.GetValue<int>());
        Assert.Equal("scan",second["id"]!.ToString());
    }

    [Fact]
    public void DifferentTargetsArgumentsAndRomsStaySeparate()
    {
        var exe = Path.GetFullPath("title.exe");
        var rom = Card("rom","Title",exe);
        rom["isEmulatorRom"] = true;
        var cards = new[] { Card("a","Title",exe), Card("b","Title",exe,"--alt"), Card("c","Title",Path.GetFullPath("other.exe")),rom };
        PlayniteParityService.DescribeTargets(cards, []);
        Assert.All(cards,c => Assert.Null(c["sharedTargetId"]));
    }
}
