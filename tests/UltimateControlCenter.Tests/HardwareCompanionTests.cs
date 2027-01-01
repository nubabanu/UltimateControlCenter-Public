using UltimateControlCenter.Services;
using Xunit;
using static UltimateControlCenter.Services.HardwareCompanions;
using Board = UltimateControlCenter.Services.NativeGpuTelemetryReader.Board;

namespace UltimateControlCenter.Tests;

public sealed class HardwareCompanionTests
{
    private static Board Make(uint vendor,uint subsystem)=>new("Display",0,vendor,"",0,subsystem);

    [Fact]
    public void VendorDoesNotAutomaticallyProveFanHealthSupport()
    {
        Board intel=Make(0x8086,0),nvidia=Make(0x10de,0x441d1da2),amd=Make(0x1002,0x00001002),
            sapphire=Make(0x1002,0x441d1da2),unknown=Make(0x1002,0);
        Assert.Equal("unknown",Compatibility("trixx",[]));
        Assert.Equal("other",Compatibility("trixx",[intel,nvidia]));
        Assert.Equal("other",Compatibility("adrenalin",[intel,nvidia]));
        Assert.Equal("other",Compatibility("trixx",[amd]));
        Assert.Equal("unknown",Compatibility("trixx",[unknown]));
        Assert.Equal("check-model",Compatibility("trixx",[intel,sapphire,amd]));
        Assert.Equal("radeon",Compatibility("adrenalin",[nvidia,amd]));
        Assert.Equal("general",Compatibility("occt",[]));
        Assert.False(IsSapphire(nvidia));
    }

    [Fact]
    public void TelemetryMustComeFromFreshPresentMonGameplay()
    {
        var live=new OverlayLiveSnapshot{IsGameActive=true,FrameSource="PresentMon",LiveFps=120,MeasurementTick=2000};
        Assert.True(HasFrameSignal(live,5000));
        Assert.False(HasFrameSignal(live,1999));
        Assert.False(HasFrameSignal(live,5001));
        live.LiveFps=0;
        Assert.False(HasFrameSignal(live,2010));
        live.LiveFps=120;
        live.FrameSource="RTSS";
        Assert.False(HasFrameSignal(live,2010));
        live.FrameSource="PresentMon";
        live.IsGameActive=false;
        Assert.False(HasFrameSignal(live,2010));
    }

    [Fact]
    public void OnlyVerifiedChoicesCanOpenWithoutArguments()
    {
        string key=new('A',64);
        Assert.True(CanOpen("trixx",key,key,true,true));
        Assert.False(CanOpen("trixx",key,key,false,true));
        Assert.False(CanOpen("trixx",key,key,true,false));
        Assert.False(CanOpen("trixx",key,new string('B',64),true,true));
        Assert.False(CanOpen("occt",null,null,true,true));
        Assert.False(CanOpen("presentmon",key,key,true,true));
        Assert.False(CanOpen("PRESENTMON",key,key,true,true));
        Assert.False(CanOpen("arbitrary",key,key,true,true));
        Assert.False(AcceptedSignature("occt",(true,"ocbase.com")));
        Assert.False(AcceptedSignature("cpuz",(true,"Intel Corporation")));
        Assert.False(AcceptedSignature("adrenalin",(false,"Advanced Micro Devices")));
        Assert.True(AcceptedSignature("adrenalin",(true,"Advanced Micro Devices")));
        Assert.True(AcceptedSignature("adrenalin",(true,"Advanced Micro Devices, Inc.")));
        Assert.False(AcceptedSignature("adrenalin",(false,"Advanced Micro Devices, Inc.")));
        Assert.False(AcceptedSignature("occt",(true,"Advanced Micro Devices, Inc.")));
        Assert.False(AcceptedSignature("adrenalin",(true,"Advanced Micro Devices Test")));
        Assert.True(AcceptedSignature("trixx",(true,"Sapphire Technology Limited")));
        Assert.True(AcceptedSignature("occt",(true,"OCBASE")));
    }

    [Fact]
    public void OptionalToolsUseSeparateInventoryAndAreNeverRequiredBySetup()
    {
        var defs=PerformanceDriversService.GetOcToolDefs();
        foreach(string id in new[]{"trixx","occt","cpuz","presentmon","adrenalin"})
        {
            Assert.True(IsOptional(id));
            Assert.False(CompanionSetupService.Checks.ContainsKey(id));
            Assert.NotNull(ExpectedSigner(id));
            if(id=="presentmon")continue;
            var def=Assert.Single(defs,d=>d.Id==id);
            Assert.StartsWith("https://",def.Url);
            Assert.All(def.Paths,p=>Assert.EndsWith(".exe",p));
        }
        Assert.False(IsOptional("rtss"));
    }
}
