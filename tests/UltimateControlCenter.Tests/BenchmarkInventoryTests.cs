using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class BenchmarkInventoryTests
{
    [Theory]
    [InlineData("")]
    [InlineData("UT2004.exe")]
    [InlineData(@"\\server\games\System\UT2004.exe")]
    [InlineData(@"C:\Games\System\..\System\UT2004.exe")]
    [InlineData(@"C:\Games\System\game.exe:UT2004.exe")]
    [InlineData(@"C:\Games\System\UT2004.exe -exec=test")]
    public void UnsupportedPathsProduceNoLaunchData(string input)
    {
        Assert.False(BenchmarkInventory.TryGetRecipe(input, out var args, out var directory));
        Assert.Empty(args);
        Assert.Empty(directory);
        var review = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(input));
        Assert.False(review.GetProperty("automated").GetBoolean());
        Assert.Equal(0, review.GetProperty("arguments").GetArrayLength());
    }

    [Fact]
    public void OfflineRecipeRequiresLocalGameDataAndRechecksOnEachRequest()
    {
        using var root = new Fixture();
        string exe = root.Executable("System", "UT2004.exe");
        root.Marker("System", "Engine.dll");
        root.Marker("System", "XGame.u");
        Assert.False(BenchmarkInventory.TryGetRecipe(exe, out _, out _));
        var map = root.Marker("Maps", "BR-BridgeOfFate.ut2");
        Assert.True(BenchmarkInventory.TryGetRecipe(exe, out var args, out var workingDirectory));
        Assert.Equal(Path.GetDirectoryName(exe), workingDirectory);
        Assert.Equal(new[] { "br-bridgeoffate?spectatoronly=1?numbots=8?quickstart=1?attractcam=1",
            "-benchmark", "-seconds=60", "-nosound" }, args);
        args[0] = "-exec=ignored";
        var review = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(exe));
        Assert.True(review.GetProperty("automated").GetBoolean());
        Assert.Equal(60, review.GetProperty("durationSeconds").GetInt32());
        Assert.DoesNotContain("ignored", review.GetRawText());
        Assert.Equal("System", review.GetProperty("workingDirectory").GetString());
        File.WriteAllBytes(map, []);
        Assert.False(BenchmarkInventory.TryGetRecipe(exe, out _, out _));
    }

    [Fact]
    public void MissingOrMalformedExecutablesAndUnrelatedGameNamesCannotBecomeBenchmarks()
    {
        using var root = new Fixture();
        var invalid = root.Marker("System", "UT2004.exe");
        File.WriteAllBytes(invalid, [77, 90]);
        var review = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(invalid));
        Assert.Equal("unavailable", review.GetProperty("kind").GetString());
        string exe = root.Executable("System", "Game.exe");
        var fallback = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(exe));
        Assert.Equal("gameplay", fallback.GetProperty("kind").GetString());
        Assert.False(fallback.GetProperty("automated").GetBoolean());
    }

    [Fact]
    public void SimulationAvailabilityDependsOnSampleAndNeverEnablesGraphicsRunner()
    {
        using var root = new Fixture();
        var exe = root.Executable(@"bin\x64", "factorio.exe");
        var missing = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(exe));
        Assert.False(missing.GetProperty("available").GetBoolean());
        root.Marker(@"data\base\menu-simulations", "menu-simulation-big-defense.zip");
        var review = JsonSerializer.SerializeToElement(BenchmarkInventory.Inspect(exe));
        Assert.Equal("simulation", review.GetProperty("kind").GetString());
        Assert.True(review.GetProperty("available").GetBoolean());
        Assert.False(review.GetProperty("automated").GetBoolean());
        Assert.False(BenchmarkInventory.TryGetRecipe(exe, out _, out _));
    }

    // Only PE and marker file presence is exercised. No processes start.
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("ucc-benchmark-");
        public string Executable(string folder, string name)
        {
            string file = Path.Combine(root.CreateSubdirectory(folder).FullName, name);
            File.Copy(Environment.ProcessPath!, file);
            return file;
        }
        public string Marker(string folder, string name)
        {
            string file = Path.Combine(root.CreateSubdirectory(folder).FullName, name);
            File.WriteAllBytes(file, [1]);
            return file;
        }
        public void Dispose() => root.Delete(true);
    }
}
