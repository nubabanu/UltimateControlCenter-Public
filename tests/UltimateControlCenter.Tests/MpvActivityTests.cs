using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class MpvActivityTests
{
    private static Dictionary<int,JsonElement> TechnicalFrame() =>
        new Dictionary<string,object>
        {
            ["pid"]=32,["pause"]=false,["current-vo"]="gpu",["current-ao"]="wasapi",
            ["hwdec-current"]="no",["time-pos"]=25.2,["width"]=1920,["height"]=800,
            ["gpu-api"]=new[]{new{name="d3d11",enabled=true}},["d3d11-warp"]="yes",["glsl-shaders"]=new[]{"file-name-not-exported"},
            ["video-target-params/gamma"]="srgb",["video-params/primaries"]="bt.709",
            ["avsync"]=-0.041,["sub-delay"]=0.21,["decoder-frame-drop-count"]=0,
            ["audio-out-params/channel-count"]=2,["audio-params/channel-count"]=6
        }.ToDictionary(p=>Index(p.Key),p=>JsonSerializer.SerializeToElement(p.Value));

    private static int Index(string key) => Array.IndexOf(CinemaAndSystemService.TechnicalProperties,key)+1;
    [Fact]
    public void ReportsActualPlaybackAndLeavesMissingFieldsUnknown()
    {
        var row=CinemaAndSystemService.ParsePlayerActivity(TechnicalFrame(),[32]);
        Assert.NotNull(row);
        Assert.True(row.SoftwareRenderer);
        Assert.Equal(1,row.ShaderCount);
        Assert.Equal(-41,row.SyncMs);
        Assert.Equal(210,row.SubtitleOffsetMs);
        Assert.Null(row.OutputDrops);
        Assert.Equal(0,row.DecoderDrops);
        Assert.Equal(2,row.OutputChannels);
        Assert.Equal(6,row.SourceChannels);
        Assert.Equal("bt.709",row.SourcePrimaries);
        Assert.Equal("srgb",row.TargetGamma);
        Assert.DoesNotContain("file-name-not-exported", JsonSerializer.Serialize(row));
    }
    [Theory]
    [InlineData("idle-active",true)]
    [InlineData("eof-reached",true)]
    [InlineData("current-vo","null")]
    [InlineData("time-pos","unavailable")]
    [InlineData("pid",99)]
    [InlineData("pause","unavailable")]
    public void UnrelatedAndInactivePlayersAreIgnored(string key,object value)
    {
        var data=TechnicalFrame();
        data[Index(key)]=JsonSerializer.SerializeToElement(value);
        Assert.Null(CinemaAndSystemService.ParsePlayerActivity(data,[32]));
    }
    [Fact]
    public void VulkanNeverReportsWarpFromAnUnrelatedOption()
    {
        var data=TechnicalFrame();
        data[Index("gpu-api")]=JsonSerializer.SerializeToElement(new[]{new{name="vulkan",enabled=true}});
        var activity=CinemaAndSystemService.ParsePlayerActivity(data,[32]);
        Assert.NotNull(activity);
        Assert.Equal("vulkan",activity.GraphicsApi);
        Assert.Null(activity.SoftwareRenderer);
    }
    [Fact]
    public void OnlyTechnicalLabelsAreShown()
    {
        var data=TechnicalFrame();
        data[Index("pause")]=JsonSerializer.SerializeToElement(true);
        data[Index("current-ao")]=JsonSerializer.SerializeToElement("user/path");
        var row=CinemaAndSystemService.ParsePlayerActivity(data,[32]);
        Assert.NotNull(row);
        Assert.True(row.Paused);
        Assert.Null(row.AudioOutput);
    }
}
