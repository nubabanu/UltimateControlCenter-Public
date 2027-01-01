using System.Net;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class CompanionActivityTests
{
    [Fact]
    public void VaultNeedsExactPathsInBothGroups()
    {
        const string save="backup:\n  path: 'Folder/Saves'\n";
        const string restore="restore:\n  path: \"Folder/Saves\"\n";
        Assert.True(CompanionSetupService.MatchesSaveVault(save+restore,@"Folder\Saves"));
        Assert.False(CompanionSetupService.MatchesSaveVault("# Folder/Saves\n"+restore,"Folder/Saves"));
        Assert.False(CompanionSetupService.MatchesSaveVault(save+save,"Folder/Saves"));
        Assert.False(CompanionSetupService.MatchesSaveVault(save+restore,"Folder/Save"));
        Assert.False(CompanionSetupService.MatchesSaveVault(save+"  path: Other\n"+restore,"Folder/Saves"));
        Assert.False(CompanionSetupService.MatchesSaveVault(save+"restore:\n  other:\n    path: Folder/Saves","Folder/Saves"));
    }

    [Fact]
    public void AHelperMayBeObservedButAnUnrelatedPythonDoesNotCount()
    {
        var table=new ProcessTableSnapshot {Stems=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {"python","HidHideWatchdog","LGTVdaemon","OpenRGB"}};
        Assert.True(CompanionSetupService.RelatedProcess("hidhide",table));
        Assert.True(CompanionSetupService.RelatedProcess("lgtv",table));
        Assert.True(CompanionSetupService.RelatedProcess("openrgb",table));
        Assert.False(CompanionSetupService.RelatedProcess("audio_analyzer",table));
        Assert.False(CompanionSetupService.RelatedProcess("hwinfo",table));
    }

    private static CompanionToolInfo Installed(string id) => new() { Id=id, Installed=true, Configured=true };

    [Fact]
    public void EveryToolHasInstructionsAndNoFeatureIsVerifiedJustBecauseItIsOpen()
    {
        Assert.Equal(33, CompanionSetupService.Checks.Count);
        foreach (var id in CompanionSetupService.Checks.Keys)
        {
            var r=CompanionSetupService.DescribeCompanion(Installed(id),new(),10100,true);
            Assert.Equal("running",r.Level);
            Assert.False(string.IsNullOrWhiteSpace(r.Purpose));
            Assert.False(string.IsNullOrWhiteSpace(r.Check));
        }
    }

    [Theory]
    [InlineData("mpv","setup")]
    [InlineData("qbittorrent","setup")]
    [InlineData("eqapo","setup")]
    [InlineData("ludusavi","setup")]
    [InlineData("whisper_cpp","installed")]
    [InlineData("lemonade_server","installed")]
    [InlineData("audio_analyzer","installed")]
    public void InstallationAndConfigAreSeparateFromActivity(string id, string level)
    {
        var item=Installed(id);
        item.IsRunning=true; // Updater's name-based heuristic is not an executable match.
        Assert.Equal(level, CompanionSetupService.DescribeCompanion(item,new(),10100,false).Level);
        item.Installed=false;
        Assert.Equal("missing", CompanionSetupService.DescribeCompanion(item,new(),10100,false).Level);
    }

    [Fact]
    public void LiveRtssRequiresActualRecentFramesFromThatSource()
    {
        var item=Installed("rtss");
        var snap=new OverlayLiveSnapshot{IsGameActive=true, RtssConnected=true, MeasurementTick=9000, FrameSource="PresentMon",LiveFps=120};
        string Read(long time=10100) => CompanionSetupService.DescribeCompanion(item,snap,time,true).Level;
        Assert.Equal("running",Read());
        snap.FrameSource="RTSS";
        Assert.Equal("signal",Read());
        Assert.Equal("running",Read(12001));
        Assert.Equal("running",Read(8500));
        snap.LiveFps=0;
        Assert.Equal("running",Read());
        snap.LiveFps=120;
        snap.IsGameActive=false;
        Assert.Equal("running",Read());
    }

    [Fact]
    public void RegistryValueOrExpiredMappingCannotStandInForReadingSm2()
    {
        var snap=new OverlayLiveSnapshot {HwInfoConnected=true, HwInfoSource="registry_vsb_gadget", HwInfoReadAtTick=9000};
        string Read(long time=10100)=>CompanionSetupService.DescribeCompanion(Installed("hwinfo"),snap,time,false).Level;
        Assert.Equal("setup", Read());
        snap.HwInfoSource="sm2_shared_memory";
        Assert.Equal("signal", Read());
        Assert.Equal("installed", Read(14001));
        snap.HwInfoSm2Expired=true;
        Assert.Equal("installed", Read());
    }

    [Theory]
    [InlineData("Ethernet","Ethernet","100.88.1.1",false)]
    [InlineData("Tailscale","VPN","100.1.1.1",false)]
    [InlineData("Tailscale","VPN","100.128.1.1",false)]
    [InlineData("Tailscale","VPN","100.64.1.1",true)]
    [InlineData("Virtual","Tailscale Tunnel","100.127.1.1",true)]
    [InlineData("Tailscale","VPN","::1",false)]
    public void InterfaceAndAddressMustBothMatch(string name, string description, string ip, bool expected) =>
        Assert.Equal(expected, CompanionSetupService.IsTailscaleAddress(name,description,IPAddress.Parse(ip)));
}
