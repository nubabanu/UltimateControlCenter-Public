using System.Drawing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class EcosystemAndHybridAiTests
{
    [Fact]
    public void GgufScorer_ClassifiesMoeDenseLightAndVisionAccurately()
    {
        var moe = AiHybridRouterAndVisionService.ScoreGgufModelForRig(
            "gemma-4-26B-A4B-it-UD-IQ4_XS.gguf", (long)(13.2 * 1073741824.0), 16.0, "RX 6950 XT");
        Assert.Equal("IQ4_XS", moe.Quant);
        Assert.Contains("MoE", moe.Architecture);
        Assert.Contains("PSU Safe (MoE)", moe.PsuSafetyBadge);
        Assert.True(moe.FitScore >= 70);

        var mxfp4 = AiHybridRouterAndVisionService.ScoreGgufModelForRig(
            "Qwen3-30B-A3B-MXFP4_MOE.gguf", (long)(12.0 * 1073741824.0), 16.0, "RX 6950 XT");
        Assert.Equal("MXFP4_MOE", mxfp4.Quant);
        Assert.Contains("PSU Safe (MoE)", mxfp4.PsuSafetyBadge);

        var denseHeavy = AiHybridRouterAndVisionService.ScoreGgufModelForRig(
            "Qwen3.8-27B-Q3_K_M.gguf", (long)(12.4 * 1073741824.0), 16.0, "RX 6950 XT");
        Assert.Equal("Dense", denseHeavy.Architecture);
        Assert.Contains("PSU Guarded", denseHeavy.PsuSafetyBadge);

        var light = AiHybridRouterAndVisionService.ScoreGgufModelForRig(
            "Qwen3-4B-Q4_K_M.gguf", (long)(2.5 * 1073741824.0), 8.0, "RTX 4060");
        Assert.Contains("PSU Safe (Light)", light.PsuSafetyBadge);
        Assert.Equal("Fits Easily", light.FitBadge);

        var mmproj = AiHybridRouterAndVisionService.ScoreGgufModelForRig(
            "mmproj-model-f16.gguf", (long)(0.6 * 1073741824.0), 8.0);
        Assert.Contains("Vision", mmproj.Architecture);
    }

    [Fact]
    public void OfflineImageForensics_DetectsHdrClippingBlackCrushAndCrashDialogs()
    {
        using (var whiteBmp = new Bitmap(320, 180))
        {
            using (var g = Graphics.FromImage(whiteBmp)) g.Clear(Color.White);
            var (jpg, f) = AiHybridRouterAndVisionService.ResizeAndAnalyzeBitmap(whiteBmp, "GameWindow", "game.exe");
            Assert.True(jpg.Length > 100);
            Assert.True(f.ClippedHighlightsPct >= 95.0);
            Assert.Contains(f.DetectedIssues, i => i.Contains("highlight clipping", StringComparison.OrdinalIgnoreCase));
        }

        using (var blackBmp = new Bitmap(320, 180))
        {
            using (var g = Graphics.FromImage(blackBmp)) g.Clear(Color.Black);
            var (_, f) = AiHybridRouterAndVisionService.ResizeAndAnalyzeBitmap(blackBmp, "UE5-FatalError Crash Reporter", "CrashReportClient");
            Assert.True(f.CrushedBlacksPct >= 95.0);
            Assert.Contains(f.DetectedIssues, i => i.Contains("crash dialog", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void AesGcmCloudSync_RoundTripsCleanlyAndRejectsWrongPassphrase()
    {
        string payload = "{\"journal\":\"Beat Boss 3\",\"rating\":9.5}";
        byte[] plain = Encoding.UTF8.GetBytes(payload);
        string cipher = CloudPartyAndSyncService.EncryptPayloadAesGcm(plain, "SuperSecretRoomPass#2026");

        Assert.DoesNotContain("Beat Boss 3", cipher);
        byte[] decrypted = CloudPartyAndSyncService.DecryptPayloadAesGcm(cipher, "SuperSecretRoomPass#2026");
        Assert.Equal(payload, Encoding.UTF8.GetString(decrypted));

        Assert.ThrowsAny<CryptographicException>(() =>
            CloudPartyAndSyncService.DecryptPayloadAesGcm(cipher, "WrongPassphrase!"));
    }

    [Fact]
    public void SentryPiiScrubberAndDsnParserAndSemVer_WorkSafely()
    {
        string raw = @"Crash in C:\Users\TestOwner\Games with Bearer eyJhbGciOiJIUzI1NiJ9.abcdef and key sk-proj1234567890abcdef1234 from 192.168.1.44 and 100.88.12.5 MAC AA:BB:CC:DD:EE:FF";
        string scrubbed = SentryTelemetryAndUpdaterService.ScrubPiiText(raw);
        Assert.DoesNotContain("TestOwner", scrubbed);
        Assert.DoesNotContain("sk-proj1234567890abcdef1234", scrubbed);
        Assert.DoesNotContain("192.168.1.44", scrubbed);
        Assert.DoesNotContain("100.88.12.5", scrubbed);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", scrubbed);

        var okDsn = SentryTelemetryAndUpdaterService.ParseSentryDsn("https://abc123def456@o99999.ingest.sentry.io/45126677");
        Assert.True(okDsn.ok);
        Assert.Equal("https://o99999.ingest.sentry.io/api/45126677/envelope/", okDsn.envelopeUrl);

        var badDsn = SentryTelemetryAndUpdaterService.ParseSentryDsn("http://insecure.example/123");
        Assert.False(badDsn.ok);

        Assert.True(SentryTelemetryAndUpdaterService.CompareSemVer("10.14.0", "10.13.1") > 0);
        Assert.True(SentryTelemetryAndUpdaterService.CompareSemVer("10.14.0", "10.9.5") > 0);
        Assert.Equal(0, SentryTelemetryAndUpdaterService.CompareSemVer("v10.14.0", "10.14.0"));
    }

    [Fact]
    public void HouseholdProfiles_ParsesMultiAccountSteamVdf()
    {
        string sampleVdf = """
        "users"
        {
            "76561198000000001"
            {
                "AccountName" "player_one"
                "PersonaName" "Player One"
                "MostRecent" "0"
                "Timestamp" "1700000000"
            }
            "76561198000000002"
            {
                "AccountName" "player_two"
                "PersonaName" "Player Two"
                "MostRecent" "1"
                "Timestamp" "1790000000"
            }
        }
        """;
        var parsed = HouseholdProfilesService.ParseSteamLoginUsersVdf(sampleVdf);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("76561198000000002", parsed[0].SteamId64);
        Assert.Equal("player_two", parsed[0].AccountName);
        Assert.True(parsed[0].MostRecent);
    }

    [Fact]
    public void MediaBridge_ParsesOfflineTracklistCleanly()
    {
        string raw = "1. Daft Punk - Derezzed\n02) Mick Gordon — BFG Division\n# comment\nHollow Knight Main Theme";
        var tracks = MediaBridgeAndDealsService.ParseTrackListText(raw);
        Assert.Equal(3, tracks.Count);
        Assert.Equal(("Daft Punk", "Derezzed"), tracks[0]);
        Assert.Equal(("Mick Gordon", "BFG Division"), tracks[1]);
        Assert.Equal(("", "Hollow Knight Main Theme"), tracks[2]);
    }

    [Fact]
    public void AllEightOfflineSoundThemes_SynthesizeBoundedAudioCleanly()
    {
        foreach (var theme in MediaBridgeAndDealsService.OfflineSoundThemes)
        {
            var (samples, peak, rms, dur) = AchievementPopupOverlayService.SynthesizeChimeSamples(theme.Id, 70, 48000);
            if (theme.Id == "silent")
            {
                Assert.Empty(samples);
                Assert.Equal(0.0, peak);
            }
            else
            {
                Assert.NotEmpty(samples);
                Assert.InRange(peak, 0.02, 0.96);
                Assert.True(rms > 0.002 && !double.IsNaN(rms));
                Assert.True(dur >= 0.7);
            }
        }
    }

    [Fact]
    public void MobileRemotePwa_GeneratesValidManifestAndHtml()
    {
        string manifest = MobileRemoteAndVoiceAlertsService.BuildMobileManifestJson();
        using var doc = JsonDocument.Parse(manifest);
        Assert.Equal("/remote", doc.RootElement.GetProperty("start_url").GetString());
        Assert.Equal("standalone", doc.RootElement.GetProperty("display").GetString());

        string html = MobileRemoteAndVoiceAlertsService.BuildMobileRemoteHtml("");
        Assert.Contains("UCC Couch Remote", html);
        Assert.Contains("/remote/api/telemetry", html);
    }

    [Fact]
    public void SteamVanityXmlExtractor_ParsesSteamId64AndRejectsInvalidXml()
    {
        string xml = "<profile><steamID64>76561198123456789</steamID64><steamID><![CDATA[TestUser]]></steamID></profile>";
        Assert.Equal("76561198123456789", MediaBridgeAndDealsService.ExtractSteamId64FromProfileXml(xml));
        Assert.Null(MediaBridgeAndDealsService.ExtractSteamId64FromProfileXml("<response><error>not found</error></response>"));
    }

    [Fact]
    public void HybridRouterConfig_DefaultsToMaxPerformanceZeroThrottle_UnlessUserOptsInToPsuGuard()
    {
        var cfg = new AiHybridRouterConfig();
        Assert.False(cfg.AutoPsuGuardEnabled);
        Assert.Equal(8.5, cfg.AutoPsuGuardThresholdGb);
        Assert.Equal("None", cfg.AutoPsuGuardTargetProfile);
        Assert.False(cfg.AutoPsuGuardMicroBatchThrottle);
    }

    [Fact]
    public void VueComponents_ContainZeroUndefinedBtnRedOrBtnXsClasses()
    {
        string? dir = AppContext.BaseDirectory;
        string? uiSrc = null;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            string cand = Path.Combine(dir, "ui-src", "src");
            if (Directory.Exists(cand)) { uiSrc = cand; break; }
            dir = Directory.GetParent(dir)?.FullName;
        }
        Assert.NotNull(uiSrc);

        var offenders = new List<string>();
        foreach (var f in Directory.EnumerateFiles(uiSrc!, "*.vue", SearchOption.AllDirectories))
        {
            string txt = File.ReadAllText(f);
            if (txt.Contains("btn-red", StringComparison.Ordinal))
                offenders.Add($"{Path.GetFileName(f)}: btn-red");
            if (txt.Contains("btn-xs", StringComparison.Ordinal))
                offenders.Add($"{Path.GetFileName(f)}: btn-xs");
        }
        Assert.Empty(offenders);
    }
}
