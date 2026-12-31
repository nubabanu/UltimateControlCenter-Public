using System.IO;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[CollectionDefinition("PcProfileSerialTests", DisableParallelization = true)]
public sealed class PcProfileSerialTestsCollectionDefinition { }

[Collection("PcProfileSerialTests")]
public class Wave3CloudPacksAndStreamingTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void MultiDomainRelayOrder_IncludesZuhalDevPrimaryAndZuhalKaradavutSecondary()
    {
        var runner = new ProcessRunner();
        using var cloud = new CloudPartyAndSyncService(runner);
        var urls = cloud.GetOrderedRelayBaseUrls(new CloudPartySyncConfig());
        Assert.Contains("https://ucc.zuhal.dev", urls);
        Assert.Contains("https://ucc.zuhalkaradavut.me", urls);
        Assert.Contains("https://ucc-party-relay.sicimzuhal.workers.dev", urls);
        Assert.Equal("https://ucc.zuhal.dev", urls[0]);
    }

    [Theory]
    [InlineData("SeamlessCoop/ersc.dll", true)]
    [InlineData("Localization/tr/Game.locres", true)]
    [InlineData("../Windows/System32/cmd.exe", false)]
    [InlineData("C:\\Games\\test.dll", false)]
    [InlineData("\\absolute\\file.ini", false)]
    [InlineData(".ucc-pack-backups/pk_1/file.ini", false)]
    public void IsSafeRelativeGamePath_BlocksPathTraversalAndRootedPaths(string path, bool expectedSafe)
    {
        Assert.Equal(expectedSafe, Wave3PartyPacksAndStreamingService.IsSafeRelativeGamePath(path));
    }

    [Fact]
    public async Task EncryptedCoopPack_RoundTripCreateInstallBackupAndRollback_WorksOffline()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ucc_wave3_test_{Guid.NewGuid():N}");
        string hostGameDir = Path.Combine(tempRoot, "HostGame");
        string friendGameDir = Path.Combine(tempRoot, "FriendGame");
        Directory.CreateDirectory(Path.Combine(hostGameDir, "SeamlessCoop"));
        Directory.CreateDirectory(friendGameDir);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(hostGameDir, "SeamlessCoop", "ersc_settings.ini"), "cooppassword = 12345");
            await File.WriteAllTextAsync(Path.Combine(hostGameDir, "dinput8.dll"), "MOD_LOADER_V2");
            await File.WriteAllTextAsync(Path.Combine(friendGameDir, "dinput8.dll"), "ORIGINAL_FRIEND_DLL");

            var runner = new ProcessRunner();
            using var cloud = new CloudPartyAndSyncService(runner);
            using var party = new FriendsAndPartyService(runner, true);
            using var wave3 = new Wave3PartyPacksAndStreamingService(runner, cloud, party);

            var createObj = await wave3.CreateAndShareCoopPackAsync(new CoopPackCreateRequest
            {
                GameName = "TestCoopGame",
                GameDir = hostGameDir,
                Kind = "coop_mod",
                Title = "Seamless Co-Op + Config",
                UploadToCloudRelay = false // 100% offline local .ucc-pack round-trip test!
            });

            using var createDoc = JsonDocument.Parse(JsonSerializer.Serialize(createObj));
            Assert.True(createDoc.RootElement.GetProperty("ok").GetBoolean());
            string shareUri = createDoc.RootElement.GetProperty("shareUri").GetString()!;
            string packId = createDoc.RootElement.GetProperty("packId").GetString()!;
            Assert.StartsWith("ucc-pack://local/", shareUri);

            // Friend installs pack -> dinput8.dll backed up, ersc_settings.ini created
            var installObj = await wave3.InstallCoopPackAsync(shareUri, targetGameDirOverride: friendGameDir);
            using var installDoc = JsonDocument.Parse(JsonSerializer.Serialize(installObj));
            Assert.True(installDoc.RootElement.GetProperty("ok").GetBoolean(), installDoc.RootElement.GetRawText());
            Assert.Equal("MOD_LOADER_V2", await File.ReadAllTextAsync(Path.Combine(friendGameDir, "dinput8.dll")));
            Assert.Equal("cooppassword = 12345", await File.ReadAllTextAsync(Path.Combine(friendGameDir, "SeamlessCoop", "ersc_settings.ini")));

            // Friend clicks 1-Click Rollback -> original dinput8.dll restored & added ersc_settings.ini removed!
            var rbObj = wave3.RollbackInstalledCoopPack(packId);
            using var rbDoc = JsonDocument.Parse(JsonSerializer.Serialize(rbObj));
            Assert.True(rbDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("ORIGINAL_FRIEND_DLL", await File.ReadAllTextAsync(Path.Combine(friendGameDir, "dinput8.dll")));
            Assert.False(File.Exists(Path.Combine(friendGameDir, "SeamlessCoop", "ersc_settings.ini")));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void WdsiPreClearanceAndCloudWorker_ContainAllWave3Capabilities()
    {
        string repo = FindRepoRoot();
        string workerJs = File.ReadAllText(Path.Combine(repo, "cloud-relay", "worker.js"));
        Assert.Contains("https://ucc.zuhal.dev", workerJs);
        Assert.Contains("https://ucc.zuhalkaradavut.me", workerJs);
        Assert.Contains("/turbo/stt", workerJs);
        Assert.Contains("/turbo/search", workerJs);
        Assert.Contains("/ice-config", workerJs);
        Assert.Contains("/swarm", workerJs);
        Assert.Contains("encrypted_pack_chunks", workerJs);

        string tempDist = Path.Combine(Path.GetTempPath(), $"ucc_wdsi_{Guid.NewGuid():N}");
        try
        {
            var runner = new ProcessRunner();
            using var cloud = new CloudPartyAndSyncService(runner);
            using var party = new FriendsAndPartyService(runner, true);
            using var wave3 = new Wave3PartyPacksAndStreamingService(runner, cloud, party);

            var res = wave3.GenerateWdsiPreClearanceBundle(tempDist);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(res));
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.False(File.Exists(Path.Combine(tempDist, "Zero-SmartScreen-Launch.cmd")));
            Assert.True(File.Exists(Path.Combine(tempDist, "WDSI-Developer-Submission-Guide.txt")));
        }
        finally
        {
            try { Directory.Delete(tempDist, recursive: true); } catch { }
        }
    }
}
