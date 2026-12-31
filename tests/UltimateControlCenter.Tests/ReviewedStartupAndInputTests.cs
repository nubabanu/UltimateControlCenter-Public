using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class ReviewedStartupAndInputTests
{
    [Fact]
    public void InputRequestMatchesWindowsNormalizationWithoutChangingTheCaller()
    {
        var request=new InputSettingsSnapshot{MouseTrails=1,KeyboardDelay=9,MouseSpeed=0,
            KeyboardSpeed=55,CursorBlinkMs=1500,WheelScrollLines=23,DoubleClickMs=120,
            SwapMouseButtons=true,StickyKeysHotkey=true};
        var expected=new InputSettingsSnapshot{MouseTrails=0,KeyboardDelay=3,MouseSpeed=1,
            KeyboardSpeed=31,CursorBlinkMs=1200,WheelScrollLines=20,DoubleClickMs=200,
            SwapMouseButtons=true,StickyKeysHotkey=true};
        Assert.Empty(InputTuningService.Mismatches(expected,InputTuningService.NormalizeRequest(request)));
        Assert.Equal(1,request.MouseTrails);
    }

    [Fact]
    public void PendingGameUnloadIsIndependentOfIdleTimeoutButHonorsGamingPreference()
    {
        Assert.True(AiAssistantService.ShouldCollectOwnedChat(false,true,false,true,-1,1));
        Assert.False(AiAssistantService.ShouldCollectOwnedChat(false,true,true,true,-1,1));
        Assert.False(AiAssistantService.ShouldCollectOwnedChat(false,false,false,true,-1,600));
        Assert.True(AiAssistantService.ShouldCollectOwnedChat(true,false,true,true,-1,0));
        Assert.False(AiAssistantService.ShouldCollectOwnedChat(false,false,false,true,600,599));
        Assert.True(AiAssistantService.ShouldCollectOwnedChat(false,false,false,true,600,600));
    }

    [Fact]
    public void ProtocolRegistrationOnlyResumesAnOwnedPartialWrite()
    {
        const string expected="ucc-handler";
        Assert.Equal("Incomplete UCC registration",Program.ProtocolRegistrationState(true,true,null,expected,expected));
        Assert.Equal("Incomplete handler preserved",Program.ProtocolRegistrationState(true,true,null,null,expected));
        Assert.Equal("Incomplete handler preserved",Program.ProtocolRegistrationState(true,false,"other",expected,expected));
        Assert.Equal("Existing handler preserved",Program.ProtocolRegistrationState(true,true,"other",expected,expected));
        Assert.Equal("This installation",Program.ProtocolRegistrationState(true,true,expected,null,expected));
        Assert.Equal("Missing",Program.ProtocolRegistrationState(false,false,null,null,expected));
    }

    [Fact]
    public void LegacyPreferenceReviewExcludesOtherProgramsCombinedValuesAndOwnedEntries()
    {
        const string exe="UltimateControlCenter.exe", pin="GpuPreference=1;";
        Assert.True(UserCustomizationAndRulesService.IsUnownedPowerPreference(exe,pin,null));
        Assert.False(UserCustomizationAndRulesService.IsUnownedPowerPreference("other.exe",pin,null));
        Assert.False(UserCustomizationAndRulesService.IsUnownedPowerPreference(exe,pin,pin));
        Assert.False(UserCustomizationAndRulesService.IsUnownedPowerPreference(exe,pin+"Other=1;",null));
        Assert.False(UserCustomizationAndRulesService.IsUnownedPowerPreference(exe,"GpuPreference=2;",null));
    }

    [Theory]
    [InlineData("{\"ActiveMicEqFile\":null}")]
    [InlineData("{\"activeHeadphoneEqFile\":null}")]
    [InlineData("{\"DeskDisplayMatch\":null}")]
    [InlineData("{\"FilmRoots\":[null]}")]
    [InlineData("{\"KnownVolumeGuids\":{\"a\":null}}")]
    public void CorruptPrimaryRequiresACompleteBackup(string backup)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(dir.FullName,"profile.json");
            File.WriteAllText(path,"{");
            File.WriteAllText(path+".prev",backup);
            Assert.Equal("unreadable",PcProfileManager.LoadProfileFile(path).State);
        }
        finally {dir.Delete(true);}
    }

    [Fact]
    public void FailedAndRepeatedRestoreKeepVerifiedBackupIntact()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            string path=Path.Combine(dir.FullName,"profile.json");
            const string damaged="{\"ActiveMicEqFile\":null}", good="{\"ActiveMicEqFile\":\"custom.txt\"}";
            File.WriteAllText(path,damaged);
            File.WriteAllText(path+".prev",good);
            var prior=PcProfileManager.LoadProfileFile(path);
            Assert.Equal("backup",prior.State);
            if (OperatingSystem.IsWindows())
            {
                using var hold=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                var failure=Record.Exception(()=>PcProfileManager.RestoreProfileFile(path,prior.Revision));
                Assert.True(failure is IOException or UnauthorizedAccessException);
                Assert.Equal(good,File.ReadAllText(path+".prev"));
                Assert.Equal(damaged,File.ReadAllText(path));
            }
            PcProfileManager.RestoreProfileFile(path,prior.Revision);
            Assert.Equal(good,File.ReadAllText(path));
            Assert.Equal(good,File.ReadAllText(path+".prev"));
            Assert.Contains(Directory.GetFiles(dir.FullName,"*.preserved-*"),f=>File.ReadAllText(f)==damaged);
            Assert.Throws<InvalidDataException>(()=>PcProfileManager.RestoreProfileFile(path,prior.Revision));
        }
        finally {dir.Delete(true);}
    }
}
