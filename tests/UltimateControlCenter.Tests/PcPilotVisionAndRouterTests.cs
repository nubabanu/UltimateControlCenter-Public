using System.Drawing;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotVisionAndRouterTests
{
    [Fact]
    public void RenderSetOfMarkJpeg_DownscalesOversized4kBitmapTo1280MaxDimension()
    {
        using var bmp = new Bitmap(3840, 2160);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.DarkSlateBlue);
        var elements = new[] { new UiaElementNode { Id = 1, Name = "Play", X = 200, Y = 200, Width = 140, Height = 50 } };

        byte[] jpeg = DesktopVisionAnnotator.RenderSetOfMarkJpeg(bmp, elements, maxDimension: 1280);
        Assert.True(jpeg.Length > 500);
        using var ms = new MemoryStream(jpeg);
        using var decoded = new Bitmap(ms);
        Assert.True(decoded.Width <= 1280 && decoded.Height <= 1280);
    }

    [Theory]
    [InlineData("```json\n{\"kind\":\"uia_click\",\"elementId\":4,\"reason\":\"Click Save\"}\n```", "uia_click", 4)]
    [InlineData("{\"kind\":\"done\",\"reason\":\"Completed task\"}", "done", 0)]
    public void ParsePilotActionResponse_HandlesFencedAndPlainJson(string raw, string expectedKind, int expectedEl)
    {
        var (ok, action, err) = DesktopVisionAnnotator.ParsePilotActionResponse(raw);
        Assert.True(ok, err);
        Assert.NotNull(action);
        Assert.Equal(expectedKind, action!.Kind);
        Assert.Equal(expectedEl, action.ElementId);
    }

    [Fact]
    public void ParsePilotActionResponse_ReturnsFalseOnInvalidNonJson()
    {
        var (ok, action, _) = DesktopVisionAnnotator.ParsePilotActionResponse("I think you should click the blue button.");
        Assert.False(ok);
        Assert.Null(action);
    }

    [Fact]
    public async Task CompleteStepAsync_CustomGatewayUnreachable_FailsClosedWhenCloudFallbackDisabled()
    {
        var cfg = new PcPilotConfig
        {
            PreferredProviderMode = "custom_gateway",
            CustomGatewayUrl = "http://127.0.0.1:1/v1",
            CustomGatewayModel = "ucc-mi300x-95b",
            AllowCloudEdgeFallback = false
        };
        var annotator = new DesktopVisionAnnotator(hybridRouter: null);
        var res = await annotator.CompleteStepAsync("sys", "user", null, cfg, CancellationToken.None);
        Assert.False(res.Ok);
        Assert.Contains("fail-closed", res.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
