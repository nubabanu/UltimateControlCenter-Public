using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AvSampleChecksTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ucc-sample-");
    private static JsonArray Frames(int stream) =>
        new(new JsonObject { ["media_type"] = "video", ["stream_index"] = stream });

    [Theory]
    [InlineData(".mkv")]
    [InlineData(".mp4")]
    public void OpeningFrameCannotClearBlankRegions(string extension)
    {
        string path = Path.Combine(root.FullName, "sample" + extension);
        byte[] bytes = new byte[512 * 1024];
        Array.Fill(bytes, (byte)42, 0, bytes.Length / 2);
        File.WriteAllBytes(path, bytes);
        long stamp = File.GetLastWriteTimeUtc(path).Ticks;
        var result = CinemaAndSystemService.VideoSampleState(path, bytes.Length, stamp, Frames(1), 1, "");
        Assert.Contains("blank", result);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path).Ticks);
    }

    [Fact]
    public void RequiresSelectedVideoStreamCleanDiagnosticsAndSameFile()
    {
        string path = Path.Combine(root.FullName, "sample.avi");
        byte[] bytes = Enumerable.Repeat((byte)42, 16384).ToArray();
        File.WriteAllBytes(path, bytes);
        long stamp = File.GetLastWriteTimeUtc(path).Ticks;
        string State(JsonArray? frames, string errors = "", int delta = 0) =>
            CinemaAndSystemService.VideoSampleState(path, bytes.Length, stamp + delta, frames, 1, errors);
        Assert.Equal("sample-decoded", State(Frames(1)));
        Assert.Equal("no-frames", State(Frames(0)));
        Assert.Equal("no-frames", State(null));
        Assert.Equal("file changed", State(Frames(1), delta: 1));
        string warning = State(Frames(1), "decoder error in private-file-name");
        Assert.Contains("errors", warning);
        Assert.DoesNotContain("private-file-name", warning);
    }

    public void Dispose() => root.Delete(true);
}
