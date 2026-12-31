using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class Wave6OpenMediaAndQualityTests
{
    private static string CreateIsolatedGameToolsDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ucc_wave6_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "ControlCenter"));
        PcProfileManager.Initialize(dir, dir, "TEST-RIG", true);
        return dir;
    }

    [Fact]
    public void ClassifyArchiveFilesIntoQualityTiers_SeparatesVideoAudioAndGameEditions_AndHonorsUserQualityPreference()
    {
        var filmFiles = JsonNode.Parse("""
        [
          { "name": "Charade_1963_Remux.mkv", "format": "Matroska", "size": "3200000000", "width": "1920", "height": "1080" },
          { "name": "Charade_1963_1080p.mp4", "format": "MPEG4", "size": "1400000000", "width": "1920", "height": "1080" },
          { "name": "Charade_1963_720p.mp4", "format": "h.264", "size": "650000000", "width": "1280", "height": "720" },
          { "name": "Charade_1963_low.mp4", "format": "512Kb MPEG4", "size": "180000000", "width": "640", "height": "360" },
          { "name": "Charade_1963_archive.torrent", "format": "Archive BitTorrent", "size": "24000" },
          { "name": "Charade_1963_meta.xml", "format": "Metadata", "size": "4096" }
        ]
        """)!.AsArray();

        var videoTiers = Wave6OpenMediaAndProtocolsService.ClassifyArchiveFilesIntoQualityTiers(
            "Charade1963", "film", "https://archive.org", filmFiles,
            prefVideo: "720p_compact", prefAudio: "flac", prefGame: "full");

        Assert.Equal(5, videoTiers.Count);
        Assert.Contains(videoTiers, x => x.TierId == "master_4k_remux" && x.IsLossless);
        Assert.Contains(videoTiers, x => x.TierId == "1080p_balanced");
        Assert.Contains(videoTiers, x => x.TierId == "720p_compact" && x.Recommended);
        Assert.Contains(videoTiers, x => x.TierId == "smallest_sd");
        Assert.Contains(videoTiers, x => x.IsTorrent);

        var audioFiles = JsonNode.Parse("""
        [
          { "name": "01_Aria_24bit.flac", "format": "24bit Flac", "size": "68000000" },
          { "name": "01_Aria_vbr.mp3", "format": "VBR MP3", "size": "9800000" },
          { "name": "01_Aria.ogg", "format": "Ogg Vorbis", "size": "7200000" },
          { "name": "01_Aria_128k.mp3", "format": "128Kbps MP3", "size": "4500000" }
        ]
        """)!.AsArray();

        var audioTiers = Wave6OpenMediaAndProtocolsService.ClassifyArchiveFilesIntoQualityTiers(
            "GoldbergVariations", "music", "https://archive.org", audioFiles,
            prefVideo: "1080p_balanced", prefAudio: "flac", prefGame: "full");

        Assert.Equal(4, audioTiers.Count);
        Assert.True(audioTiers[0].IsLossless);
        Assert.True(audioTiers[0].Recommended);
        Assert.Equal("FLAC", audioTiers[0].Format);
    }

    [Fact]
    public async Task Wave6Config_AllowsTogglingEveryProvider_MasksPersonalKeys_AndResetsCleanly()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var hydraSteam = new HydraAndSteamService(runner);
            var dl = new DownloadsTrackerService(runner, hydraSteam);
            var musicDl = new CollectionsAndMusicDlService(runner);
            using var userCustom = new UserCustomizationAndRulesService(runner);
            var wave6 = new Wave6OpenMediaAndProtocolsService(runner, dl, musicDl, userCustom);

            using var doc = JsonDocument.Parse("""
            {
              "internetArchiveEnabled": false,
              "itchIoApiKey": "itch_personal_secret_987654",
              "jamendoClientId": "jam_client_123456",
              "defaultVideoQuality": "master_4k_remux",
              "defaultAudioQuality": "mp3_320",
              "defaultRadioQuality": "flac_lossless"
            }
            """);
            var serOpts = new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            var updatedJson = JsonSerializer.Serialize(wave6.UpdateConfig(doc.RootElement), serOpts);
            Assert.DoesNotContain("itch_personal_secret_987654", updatedJson);
            Assert.Contains("itc••••654", updatedJson);
            Assert.Contains("master_4k_remux", updatedJson);
            Assert.Contains("mp3_320", updatedJson);

            // Disabled provider strictly respects toggle
            var disabledRes = JsonSerializer.Serialize(await wave6.SearchInternetArchiveAsync("Charade", "film", 10), serOpts);
            Assert.Contains("\"disabled\":true", disabledRes);

            // Factory reset restores defaults cleanly
            var resetJson = JsonSerializer.Serialize(wave6.ResetToDefaults(), serOpts);
            Assert.Contains("\"internetArchiveEnabled\":true", resetJson);
            Assert.Contains("\"defaultAudioQuality\":\"flac\"", resetJson);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void UpsertSyncedTorznabIndexers_DeduplicatesUrlsAndPreservesExistingIndexers()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            using var userCustom = new UserCustomizationAndRulesService(runner);
            var batch1 = new[]
            {
                new CustomMediaIndexerEntry { Id = "prw_1", Name = "Prowlarr • PublicTrackerA", Domain = "film", Kind = "torznab", Url = "http://127.0.0.1:9696/1/api", ApiKey = "k1" },
                new CustomMediaIndexerEntry { Id = "prw_2", Name = "Prowlarr • SeriesTrackerB", Domain = "tv", Kind = "torznab", Url = "http://127.0.0.1:9696/2/api", ApiKey = "k1" }
            };
            var r1 = userCustom.UpsertSyncedTorznabIndexers(batch1);
            Assert.Equal(2, r1.Added);
            Assert.Equal(0, r1.Updated);

            // Re-syncing updates in place instead of creating duplicates
            var r2 = userCustom.UpsertSyncedTorznabIndexers(batch1);
            Assert.Equal(0, r2.Added);
            Assert.Equal(2, r2.Updated);
            Assert.Equal(r1.Total, r2.Total);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void BatchMetadataPersistence_WritesAllDiscoverEntriesInSingleAtomicFlushAndReadsBackO1()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var meta = new MetadataEnrichmentService(runner);
            var batch = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i <= 80; i++)
            {
                string id = $"tt9000{i:D3}";
                batch[id] = new JsonObject
                {
                    ["imdbId"] = id,
                    ["enrichedV2"] = true,
                    ["parentsGuide"] = new JsonObject
                    {
                        ["nudity"] = new JsonObject { ["severity"] = (i % 4 == 0) ? "Severe" : "Mild" }
                    }
                };
            }

            meta.SaveDiscoverFilmEntriesBatch(batch);

            Assert.Equal("Severe", meta.GetDiscoverFilmEntry("tt9000004")?["parentsGuide"]?["nudity"]?["severity"]?.GetValue<string>());
            Assert.Equal("Mild", meta.GetDiscoverFilmEntry("tt9000005")?["parentsGuide"]?["nudity"]?["severity"]?.GetValue<string>());
            Assert.Equal(80, meta.GetDiscoverFilmCache().Count);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}
