using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AvRecoveryTests
{
    [Fact]
    public void MpcFallbackPreservesBlurAndRelativePosition()
    {
        var edit=JsonSerializer.SerializeToElement(new {fontSize=22});
        var changes=CinemaAndSystemService.PrepareCinemaChanges(edit,new(),()=>null,out _);
        string style=Assert.IsType<string>(Assert.Single(changes).Value);
        var fields=style.Split(';');
        Assert.Equal(34,fields.Length);
        Assert.Equal("22.000000",fields[20]);
        Assert.Equal("0",fields[28]);
        Assert.Equal("2",fields[33]);
        Assert.Throws<InvalidDataException>(()=>CinemaAndSystemService.PrepareCinemaChanges(
            edit,new(),()=>string.Join(';',fields.Take(33)),out _));
    }

    [Fact]
    public void OriginalFormatRoundTripsWithoutSerializingDerivedFormats()
    {
        var before=new AudioAndMicService.EndpointPcm(6,32,24,96000,0x3f,true);
        var original=new AudioAndMicService.TemporaryFormat("speakers",before);
        var json=JsonSerializer.Serialize(original);
        Assert.DoesNotContain("Compatible",json);
        Assert.Equal(original,JsonSerializer.Deserialize<AudioAndMicService.TemporaryFormat>(json));
    }

    [Fact]
    public void ValidJsonWithInvalidSchemaRestoresAndKeepsTheGoodBackup()
    {
        var root=Directory.CreateTempSubdirectory("ucc-av-recovery-");
        try
        {
            string path=Path.Combine(root.FullName,"evidence.json");
            File.WriteAllText(path,"[]");
            File.WriteAllText(path+".prev","[7]");
            var value=CinemaAndSystemService.ReadVerified<int[]>(path,a=>a.Length>0,()=>[],out var status);
            Assert.Equal(7,Assert.Single(value));
            Assert.Equal("recovered",status);
            Assert.Equal("[7]",File.ReadAllText(path));
            Assert.Equal("[7]",File.ReadAllText(path+".prev"));
        }
        finally{root.Delete(true);}
    }

    [Fact]
    public void ModeFallbackRequiresOnePanelAndExactIdentityWins()
    {
        var a=new AvScreen("Monitor",60,200,false,Panel:"a");
        var b=a with {Panel="b"};
        var preview=new AvScreen("TV120",120,500,true,WindowsId:"preview");
        AvScreen[] screens=[a,b,preview];
        Assert.Null(CinemaAndSystemService.SelectAvScreen(a,screens,"Monitor"));
        Assert.Equal(b,CinemaAndSystemService.SelectAvScreen(a,screens,b.Identity));
        Assert.Equal(preview,CinemaAndSystemService.SelectAvScreen(a,screens,"TV120"));
    }

    [Fact]
    public void ReadOnlyConvolutionCheckInspectsActiveIncludes()
    {
        const string cfg=@"Include: HeSuVi\hesuvi.txt";
        const string second="Include: hesuvi-cinematic.txt";
        const string effect=@"Convolution: HeSuVi\hrir\room.wav";
        Assert.True(AudioAndMicService.ConvolutionConflict(cfg+"\n"+second,"",effect,effect));
        Assert.True(AudioAndMicService.ConvolutionConflict(cfg,second,effect,effect));
        Assert.False(AudioAndMicService.ConvolutionConflict(cfg,"# "+second,effect,effect));
        Assert.False(AudioAndMicService.ConvolutionConflict(cfg,second,"# "+effect,effect));
    }

    [Fact]
    public void RouterStopOnlyMatchesTheRegisteredMatrixScript()
    {
        const string script=@"C:\Test Folder\Start-MultiAudioRouter.ps1";
        string invocation="pwsh -NoLogo -NoProfile -File \""+script+"\" -TargetPatterns \"USB headset\"";
        Assert.True(NativeAudioRouterService.LegacyRouterCommand(invocation,script));
        Assert.False(NativeAudioRouterService.LegacyRouterCommand(invocation,@"D:\Start-MultiAudioRouter.ps1"));
        Assert.False(NativeAudioRouterService.LegacyRouterCommand(invocation+"; Write-Output 1",script));
        Assert.False(NativeAudioRouterService.LegacyRouterCommand("pwsh -EncodedCommand AAA",script));
        Assert.False(NativeAudioRouterService.LegacyRouterCommand("pwsh -File another.ps1",script));
    }

    [Fact]
    public void CustomDisplayMatchesAndExplicitEndpointSelectionWorkTogether()
    {
        static AvOutput Device(string name)=>new("{0.0.0.00000000}."+Guid.NewGuid().ToString("B"),name,2,48000,false,false,false);
        var desk=Device("Office HDMI 1");var tv=Device("Cinema HDMI 2");
        var match=CinemaAndSystemService.MatchSceneOutputs(new(),[desk,tv],false,"HDMI","Office");
        Assert.Equal(tv,match.Tv);
        var chosen=CinemaAndSystemService.MatchSceneOutputs(new(Tv:desk.Id),[desk,tv],false,"Cinema","Office");
        Assert.Equal(desk,chosen.Tv);
    }
}
