using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public class GameReview90Tests
{
    [Fact]
    public void QuarantineRequiresTheReviewedBytesAndPreservesThem()
    {
        string directory=Directory.CreateTempSubdirectory("ucc-incident-").FullName;
        try
        {
            string path=Path.Combine(directory,"incident.json"),key="fixture";
            File.WriteAllText(path,"{bad");
            var first=GameIncident.Open(path,key)!;
            Assert.Empty(first.Id);
            Assert.NotEmpty(first.RepairRevision);
            File.WriteAllText(path,"{newer");
            Assert.False(GameIncident.Acknowledge(path,key,first.RepairRevision));
            var changed=GameIncident.Open(path,key)!;
            Assert.True(GameIncident.Acknowledge(path,key,changed.RepairRevision));
            Assert.Null(GameIncident.Open(path,key));
            Assert.Equal("{newer",File.ReadAllText(Assert.Single(Directory.GetFiles(directory,"*.invalid"))));
            Assert.False(GameIncident.Acknowledge(path,key,changed.RepairRevision));
        }
        finally {Directory.Delete(directory,true);}
    }

    [Fact]
    public void VerificationRecoversWithoutKeepingFailureLabels()
    {
        var target=new AvSessionReading("fixture","foreground",5,"desk","verified-high","AboveNormal",
            "verified-cap-90",DateTime.UtcNow,ObservedCap:90);
        var bad=GameSessionLease.Recheck(target,false,false,false);
        Assert.Equal("unverified-cap",bad.Pace);
        Assert.Equal(0,bad.ObservedCap);
        Assert.Equal("changed",bad.Priority);
        Assert.Equal("not-verified",bad.Power);
        var good=GameSessionLease.Recheck(target,true,true,true);
        Assert.Equal(target.Power,good.Power);
        Assert.Equal(target.Priority,good.Priority);
        Assert.Equal(target.Pace,good.Pace);
        Assert.Equal(90,good.ObservedCap);
    }

    [Fact]
    public void MatchModsAndSteamByInstallationWithoutTitleFallback()
    {
        const string first=@"C:\fixture\a\game.exe", second=@"C:\fixture\b\game.exe";
        JsonObject Game(string id,string exe)=>new() {["id"]=id,["name"]="Same",["exe"]=exe,
            ["isInstalled"]=true,["steamAppId"]="22",["verifiedSteamInstall"]=true};
        var a=Game("first",first);
        var b=Game("second",second);
        Assert.Equal("second",GamesCoopAndOverlaysService.CanonicalModId([a,b],second,@"C:\fixture\b\coop.exe"));
        Assert.Empty(GamesCoopAndOverlaysService.CanonicalModId([a],"",second));
        Assert.False(GamesCoopAndOverlaysService.VerifiedSteamTarget(a,"first","22",second));
        Assert.True(GamesCoopAndOverlaysService.VerifiedSteamTarget(a,"first","22",first));
        a["verifiedSteamInstall"]=false;
        Assert.False(GamesCoopAndOverlaysService.VerifiedSteamTarget(a,"first","22",first));
        Assert.True(GamesCoopAndOverlaysService.ShellGameTarget(@"C:\fixture\launch.LNK"));
        Assert.False(GamesCoopAndOverlaysService.ShellGameTarget(@"C:\fixture\movie.mp4"));
        Assert.False(GamesCoopAndOverlaysService.ShellGameTarget("launch.cmd"));
    }
}
