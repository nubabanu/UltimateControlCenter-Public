using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class AchievementParsersAndGogGuardTests
{
    [Fact]
    public void InspectGogOfflineStatus_RejectsSteamGameBundlingUnusedGalaxyDll()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UCC_Test_SteamWithGalaxy_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "Game_Data", "Plugins"));
            // Even if a Steam build has a stray Galaxy64.dll and/or gog info alongside steam_api64.dll, it MUST be rejected!
            File.WriteAllText(Path.Combine(dir, "goggame-1234567.info"), """{"gameId":"1234567","rootGameId":"1234567","name":"Steam Hybrid Test"}""");
            File.WriteAllBytes(Path.Combine(dir, "steam_api64.dll"), new byte[128]);
            File.WriteAllBytes(Path.Combine(dir, "Game_Data", "Plugins", "Galaxy64.dll"), BuildMinimalPe(0x8664));

            var status = AchievementsAndJournalService.InspectGogOfflineStatus(dir, "Steam Hybrid Test");
            Assert.False(status.IsGogGame, "Steam game containing steam_api64.dll MUST never be treated as a standalone GOG build!");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void InspectGogOfflineStatus_AcceptsGenuineStandaloneGogBuild()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UCC_Test_RealGog_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "goggame-1424833036.info"), """{"gameId":"1424833036","rootGameId":"1424833036","name":"Streets of Rage 4"}""");
            File.WriteAllBytes(Path.Combine(dir, "Galaxy64.dll"), BuildMinimalPe(0x8664));

            var status = AchievementsAndJournalService.InspectGogOfflineStatus(dir, "Streets of Rage 4");
            Assert.True(status.IsGogGame);
            Assert.True(status.HasGalaxyDll);
            Assert.Equal("1424833036", status.GogProductId);
            Assert.Equal("x64", status.DllArch);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void MergeNemirtingasGalaxyEmuAchievements_ParsesUnlockedAndTimestamps()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UCC_Test_Nemirtingas_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string prodDir = Path.Combine(dir, "1234567890", "1424833036");
            Directory.CreateDirectory(prodDir);
            string achFile = Path.Combine(prodDir, "achievements.json");
            File.WriteAllText(achFile, """
            [
              { "api_name": "ACH_ONE", "earned": true, "earned_time": 1766700000 },
              { "api_name": "ACH_TWO", "earned": false, "earned_time": 0 }
            ]
            """);

            var map = new Dictionary<string, AchievementsAndJournalService.EmuAchBucket>(StringComparer.OrdinalIgnoreCase);
            AchievementsAndJournalService.MergeNemirtingasGalaxyEmuAchievements(map, achFile);

            Assert.True(map.ContainsKey("gog:1424833036") || map.Values.Any(b => b.Unlocked.ContainsKey("ACH_ONE")),
                "Expected Nemirtingas achievements.json unlock ACH_ONE to be parsed.");
            var bucket = map.Values.First(b => b.Unlocked.ContainsKey("ACH_ONE"));
            Assert.Equal(1766700000L, bucket.Unlocked["ACH_ONE"]);
            Assert.DoesNotContain("ACH_TWO", bucket.Unlocked.Keys);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void IsHealthyPlayableInstall_RejectsEmptyOrTinyPartialStubs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UCC_Test_Stub_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(dir);
            string fakeExe = Path.Combine(dir, "FakeUnityGame.exe");
            Directory.CreateDirectory(Path.Combine(dir, "FakeUnityGame_Data"));
            File.WriteAllBytes(fakeExe, new byte[2048]); // Missing UnityPlayer.dll!

            Assert.False(HydraParityService.IsHealthyPlayableInstall(dir, fakeExe));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ReadStandaloneGogDiskMetadata_ReadsBuildIdAndOfflineEmuMarkers()
    {
        string dir = Path.Combine(Path.GetTempPath(), "UCC_Test_ElecHeadGog_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "ngalaxye_settings"));
            File.WriteAllText(Path.Combine(dir, "goggame-1940525359.info"), """{"gameId":"1940525359","rootGameId":"1940525359","name":"ElecHead","version":1}""");
            File.WriteAllText(Path.Combine(dir, "goggame-1940525359.id"), """{"buildId":"55072554196182311"}""");

            var meta = UniversalGameUpdaterService.ReadStandaloneGogDiskMetadata(dir);
            Assert.Equal("1940525359", meta.ProductId);
            Assert.Equal("55072554196182311", meta.BuildId);
            Assert.Equal("", meta.Version); // schema version 1 must not be mistaken for game version
            Assert.True(meta.HasOfflineGalaxyEmu);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Theory]
    [InlineData("goggalaxy://openGameView/1940525359", true, "goggalaxy")]
    [InlineData("steam://open/downloads", true, "steam")]
    [InlineData("legendary://update/Sugar", true, "legendary")]
    [InlineData("https://pixeldrain.com/u/DYnZ5iXL", false, "")]
    [InlineData("magnet:?xt=urn:btih:03FD8B81DCE66944F87EE67BD780317DC02D61D5", false, "")]
    public void TryClassifyLauncherProtocolUri_InterceptsCustomLauncherSchemesBeforeHttpClient(string uri, bool expected, string expectedScheme)
    {
        bool actual = UniversalGameUpdaterService.TryClassifyLauncherProtocolUri(uri, out string scheme);
        Assert.Equal(expected, actual);
        Assert.Equal(expectedScheme, scheme);
    }

    [Fact]
    public void IsDeltaPatchCandidate_RecognizesCrackFixAndExcludesUnmanagedGogProtocol()
    {
        Assert.True(UniversalGameUpdaterService.IsDeltaPatchCandidate(
            "hydra-full",
            "Black Myth Wukong (2024) [Ru/Multi] (30.04.2026) CrackFix voices38",
            false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate(
            "gog-client-unmanaged",
            "ElecHead GOG Build 1.0.5.1 (2022-01-04)",
            false));
        Assert.False(UniversalGameUpdaterService.IsDeltaPatchCandidate(
            "gog-official",
            "Hollow Knight: Silksong GOG Build 1.1.33502",
            false));

        var unmanagedOnly = new CachedUpstreamCheckResult
        {
            UpdateAvailable = true,
            LatestVersion = "2.1.28",
            Candidates = new List<UpstreamUpdateCandidate>
            {
                new()
                {
                    Kind = "gog-client-unmanaged",
                    IsNewerThanLocal = true,
                    ReleaseTitle = "Factorio GOG Build 2.1.28",
                    Links = new List<UpstreamLinkOption> { new() { Uri = "goggalaxy://openGameView/1238653230", Label = "Open GOG Galaxy" } }
                }
            }
        };
        var deliv = UniversalGameUpdaterService.ClassifyUpdateDelivery("GOG", false, true, unmanagedOnly);
        Assert.Equal("patch_announced", deliv.Type);
        Assert.False(deliv.HasDeltaPatch);
        Assert.False(deliv.HasFullRedownload);
    }

    [Fact]
    public void ScenePatchParserAndSequelGuard_ExtractsSpacedVersionsAndRejectsWrongSequels()
    {
        Assert.Equal("1.5.9.0", UniversalGameUpdaterService.ExtractVersionFromText("Resident Evil 4 Gold Edition Update v1 5 9 0-RUNE"));
        Assert.Equal("2.0.5", UniversalGameUpdaterService.ExtractVersionFromText("Imperator Rome Augustus Update v2 0 5-RUNE"));
        Assert.Equal("2024.12.04", UniversalGameUpdaterService.ExtractVersionFromText("Teardown Folkrace Update v20241204-TENOKE"));

        Assert.True(UniversalGameUpdaterService.IsMatchingStandalonePatchTitle("Resident Evil 4", "Resident Evil 4 Gold Edition Update v1 5 9 0-RUNE"));
        Assert.False(UniversalGameUpdaterService.IsMatchingStandalonePatchTitle("Resident Evil 4", "Resident Evil 7 Biohazard Gold Edition Update v20210419-PLAZA"));
        Assert.False(UniversalGameUpdaterService.IsMatchingStandalonePatchTitle("Resident Evil 4", "Resident Evil Village Update v1 2 3 9-RUNE"));
        Assert.True(UniversalGameUpdaterService.IsMatchingStandalonePatchTitle("Teardown", "Teardown Relics of Barkuna Update v2 3 0-RUNE"));
    }

    [Fact]
    public void IsFalsePositiveCandidateForGame_FiltersMultiGameBundlesAndCrossStoreMismatches()
    {
        // Multi-game anthology packs
        Assert.True(UniversalGameUpdaterService.IsFalsePositiveCandidateForGame(
            "Devotion", "1.0.5", true, "RuTracker & Rutor",
            "返校 / Detention + 還願 / Devotion [P] (1.4.0 + 1 DLC / 1.0.5 + 1 DLC)", "1.4.0"));
        Assert.True(UniversalGameUpdaterService.IsFalsePositiveCandidateForGame(
            "Railroad Tycoon II", "0.1", false, "RuTracker & Rutor",
            "Sid Meier's Railroad Tycoon Deluxe / Railroad Tycoon 2 Platinum / Railroad Tycoon 3 (2.0 / 1.56 / 1.05)", "2.0"));

        // Persona 5 Royal 1.03B -> 1.3B leading-zero typo
        Assert.True(UniversalGameUpdaterService.IsFalsePositiveCandidateForGame(
            "Persona 5 Royal", "1.0.3", true, "SteamGG",
            "Persona 5 Royal Free Download [v1.3B + Bonus OST]", "1.3B",
            new[] { "1.3B", "1.03B", "1.0.0" }));

        // Kingdom Come: Deliverance II Steam 1.5.6 vs GOG internal build counter 1.5.58
        Assert.True(UniversalGameUpdaterService.IsFalsePositiveCandidateForGame(
            "Kingdom Come: Deliverance II", "1.5.6", true, "GOG",
            "Kingdom Come: Deliverance II v1.5.58", "1.5.58"));
    }

    [Fact]
    public async Task SmartZipRangeDeltaEngine_DownloadsOnlyChangedFilesViaHttp206AndVerifiesCrc32()
    {
        string root = Path.Combine(Path.GetTempPath(), "UCC_Test_SmartZipDelta_" + Guid.NewGuid().ToString("N")[..8]);
        string installDir = Path.Combine(root, "Installed");
        string stageDir = Path.Combine(root, "Stage");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(stageDir);

        try
        {
            // Create 8 large unchanged "pak" files (256 KB each = 2 MB) + 1 old exe in installDir
            var rng = new Random(42);
            var unchangedPayloads = new Dictionary<string, byte[]>();
            for (int i = 0; i < 8; i++)
            {
                byte[] data = new byte[262144];
                rng.NextBytes(data);
                string rel = $"Content\\pakchunk{i}.pak";
                string full = Path.Combine(installDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(full, data);
                unchangedPayloads[rel] = data;
            }
            File.WriteAllText(Path.Combine(installDir, "Game.exe"), "OLD_V1_0_BINARY_CONTENT");

            // Build remote v1.1 .zip containing wrapper folder "MyGame v1.1/" + the 8 identical pak files + updated Game.exe + new PatchNotes.txt
            byte[] zipBytes;
            using (var ms = new MemoryStream())
            {
                using (var za = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var kv in unchangedPayloads)
                    {
                        var ent = za.CreateEntry("MyGame v1.1/" + kv.Key.Replace('\\', '/'), CompressionLevel.Fastest);
                        await using var es = ent.Open();
                        await es.WriteAsync(kv.Value);
                    }
                    var exeEnt = za.CreateEntry("MyGame v1.1/Game.exe", CompressionLevel.Optimal);
                    await using (var es = exeEnt.Open())
                        await es.WriteAsync(Encoding.UTF8.GetBytes("NEW_V1_1_PATCHED_BINARY_CONTENT_12345"));

                    var noteEnt = za.CreateEntry("MyGame v1.1/PatchNotes.txt", CompressionLevel.Optimal);
                    await using (var es = noteEnt.Open())
                        await es.WriteAsync(Encoding.UTF8.GetBytes("Fixed HDR & physics in v1.1!"));
                }
                zipBytes = ms.ToArray();
            }

            var handler = new InMemoryHttpRangeZipHandler(zipBytes);
            using var http = new HttpClient(handler);
            var runner = new ProcessRunner();
            var hydraParity = new HydraParityService(runner);

            string completedDeltaFolder = "";
            var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var start = await hydraParity.TryStartSmartZipRangeDeltaDownloadAsync(
                "https://cdn.example.test/MyGame_v1.1.zip",
                "MyGame (1.1)",
                installDir,
                stageDir,
                customHttpForTests: http);

            Assert.True(start.Supported, start.Reason);
            Assert.False(start.AlreadyIdentical);
            Assert.Equal(2, start.ChangedFiles);
            Assert.Equal(10, start.TotalFiles);
            Assert.NotNull(start.Job);

            hydraParity.AttachInPlaceUpgradeCallback(start.Job!.Id, (job, path) =>
            {
                completedDeltaFolder = path;
                job.Status = "Completed";
                tcs.TrySetResult(path);
                return Task.CompletedTask;
            });

            // If worker finished before callback attached, check status too
            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (start.Job.Status == "Downloading" && !tcs.Task.IsCompleted && !waitCts.IsCancellationRequested)
                await Task.Delay(50, waitCts.Token);
            string outDir = string.IsNullOrEmpty(completedDeltaFolder) ? start.Job.TargetPath : completedDeltaFolder;

            Assert.True(File.Exists(Path.Combine(outDir, "Game.exe")));
            Assert.True(File.Exists(Path.Combine(outDir, "PatchNotes.txt")));
            Assert.False(File.Exists(Path.Combine(outDir, "Content", "pakchunk0.pak")), "Unchanged 256 KB pak files must NOT be re-downloaded!");
            Assert.Equal("NEW_V1_1_PATCHED_BINARY_CONTENT_12345", File.ReadAllText(Path.Combine(outDir, "Game.exe")));

            // Verify massive HTTP bandwidth savings (<15% of total 2 MB+ .zip transferred!)
            Assert.True(handler.TotalBytesServed < zipBytes.Length * 0.15,
                $"Expected <15% HTTP bytes transferred, but served {handler.TotalBytesServed} of {zipBytes.Length} bytes.");

            // Apply changed files to installDir, then re-run and verify 0-byte AlreadyIdentical detection!
            File.Copy(Path.Combine(outDir, "Game.exe"), Path.Combine(installDir, "Game.exe"), overwrite: true);
            File.Copy(Path.Combine(outDir, "PatchNotes.txt"), Path.Combine(installDir, "PatchNotes.txt"), overwrite: true);

            var secondCheck = await hydraParity.TryStartSmartZipRangeDeltaDownloadAsync(
                "https://cdn.example.test/MyGame_v1.1.zip",
                "MyGame (1.1)",
                installDir,
                stageDir,
                customHttpForTests: http);
            Assert.True(secondCheck.Supported);
            Assert.True(secondCheck.AlreadyIdentical);
            Assert.Equal(0, secondCheck.ChangedFiles);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private sealed class InMemoryHttpRangeZipHandler : HttpMessageHandler
    {
        private readonly byte[] _data;
        private long _served;
        public long TotalBytesServed => Interlocked.Read(ref _served);
        public InMemoryHttpRangeZipHandler(byte[] data) => _data = data;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var range = request.Headers.Range?.Ranges.FirstOrDefault();
            if (range == null || !range.From.HasValue)
            {
                Interlocked.Add(ref _served, _data.Length);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(_data)
                });
            }

            long from = Math.Clamp(range.From.Value, 0, _data.Length - 1);
            long to = range.To.HasValue ? Math.Clamp(range.To.Value, from, _data.Length - 1) : (_data.Length - 1);
            int len = (int)(to - from + 1);
            byte[] slice = new byte[len];
            Buffer.BlockCopy(_data, (int)from, slice, 0, len);
            Interlocked.Add(ref _served, len);

            var content = new ByteArrayContent(slice);
            content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, _data.Length);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = content
            });
        }
    }

    private static byte[] BuildMinimalPe(ushort machine)
    {
        var bytes = new byte[256];
        bytes[0] = 0x4D; bytes[1] = 0x5A; // MZ
        BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
        bytes[0x80] = 0x50; bytes[0x81] = 0x45; bytes[0x82] = 0x00; bytes[0x83] = 0x00; // PE\0\0
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }
}
