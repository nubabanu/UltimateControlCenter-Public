using System.IO.Compression;
using System.Text;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class UniversalSubtitleAndYtMusicLyricsTests
{
    [Fact]
    public void ParseVideoTargetDescriptor_DistinguishesFeatureFilmFromTvEpisode()
    {
        var film = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(
            @"E:\Films\Titus (1999) (1080p BluRay x265 HEVC 10bit AAC 5.1 Tigole)\Titus (1999) (1080p BluRay x265 10bit Tigole).mkv",
            explicitImdbId: "tt0120866",
            durationSec: 9746.5,
            videoFps: 23.976);

        Assert.False(film.IsEpisode);
        Assert.Equal("Titus", film.CleanTitle);
        Assert.Equal(1999, film.Year);
        Assert.Equal("tt0120866", film.ImdbId);
        Assert.Contains("bluray", film.ReleaseTokens);
        Assert.Contains("tigole", film.ReleaseTokens);

        var ep = UniversalSubtitleMatchAndSyncEngine.ParseVideoTargetDescriptor(
            @"D:\Series\The Twilight Zone (2019)\Season 1\The.Twilight.Zone.2019.S01E04.720p.AMZN.WEBRip.x264.mkv",
            durationSec: 2680.0);

        Assert.True(ep.IsEpisode);
        Assert.Equal(1, ep.Season);
        Assert.Equal(4, ep.Episode);
        Assert.Equal("The Twilight Zone", ep.CleanTitle);
        Assert.Equal(2019, ep.Year);
        Assert.Contains("webrip", ep.ReleaseTokens);
    }

    [Fact]
    public void ComputeOpenSubtitlesMovieHash_ComputesDeterministic64BitHash()
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"ucc_oshash_{Guid.NewGuid():N}.bin");
        try
        {
            byte[] payload = new byte[200_000];
            for (int i = 0; i < payload.Length; i++)
                payload[i] = (byte)((i * 31 + 17) & 0xFF);
            File.WriteAllBytes(tmp, payload);

            var (hash1, hex1, len1) = UniversalSubtitleMatchAndSyncEngine.ComputeOpenSubtitlesMovieHash(tmp);
            var (hash2, hex2, len2) = UniversalSubtitleMatchAndSyncEngine.ComputeOpenSubtitlesMovieHash(tmp);

            Assert.NotEqual(0UL, hash1);
            Assert.Equal(16, hex1.Length);
            Assert.Equal(200_000L, len1);
            Assert.Equal(hash1, hash2);
            Assert.Equal(hex1, hex2);
            Assert.Equal(len1, len2);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [Fact]
    public void EvaluateSubtitleHealth_RejectsTitus48MinTvSubOn162MinFilm_AndRejectsForcedAndCollapsed()
    {
        // 1) Simulate 48.1-minute HBO Rome S01E01 subtitle saved onto 162.4-minute Titus (1999) feature film
        var wrongTvSubSb = new StringBuilder();
        for (int i = 1; i <= 420; i++)
        {
            long startMs = i * 6_800L; // ends at ~2856s = 47.6 min
            wrongTvSubSb.AppendLine(i.ToString())
                .AppendLine($"{UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(startMs)} --> {UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(startMs + 2500)}")
                .AppendLine("Pullo, formation! Hold the line for the Thirteenth!")
                .AppendLine();
        }
        string wrongRaw = wrongTvSubSb.ToString();
        var wrongCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(wrongRaw);
        var titusVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(wrongCues, wrongRaw, videoDurationSec: 9746.5);

        Assert.False(titusVerdict.IsValidForSave);
        Assert.Equal("wrong_work_or_cut", titusVerdict.IssueCode);

        // 2) Forced-only 4-cue subtitle on a 100-minute movie
        string forcedRaw = """
            1
            00:12:10,000 --> 00:12:13,000
            Berlin, 1945

            2
            00:44:00,000 --> 00:44:03,000
            Three Weeks Later

            3
            01:18:10,000 --> 01:18:13,000
            Sector 4

            4
            01:31:00,000 --> 01:31:03,000
            End of Report
            """;
        var forcedVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(
            Wave4SemanticMediaAndHardwareService.ParseSrtCues(forcedRaw), forcedRaw, videoDurationSec: 6040.0);
        Assert.False(forcedVerdict.IsValidForSave);
        Assert.Equal("forced_only", forcedVerdict.IssueCode);

        // 3) Collapsed timestamps (40 cues all packed inside first 15 seconds on a 104-minute movie)
        var collapsedSb = new StringBuilder();
        for (int i = 1; i <= 40; i++)
        {
            collapsedSb.AppendLine(i.ToString())
                .AppendLine($"00:00:{i / 4:D2},100 --> 00:00:{i / 4:D2},900")
                .AppendLine("Collapsed dialogue line.")
                .AppendLine();
        }
        string collapsedRaw = collapsedSb.ToString();
        var collapsedVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(
            Wave4SemanticMediaAndHardwareService.ParseSrtCues(collapsedRaw), collapsedRaw, videoDurationSec: 6200.0);
        Assert.False(collapsedVerdict.IsValidForSave);
        Assert.Equal("corrupted_timestamps", collapsedVerdict.IssueCode);

        // 4) Healthy full-length 156m / 162.4m movie subtitle
        var healthySb = new StringBuilder();
        for (int i = 1; i <= 900; i++)
        {
            long sMs = 45_000L + i * 10_350L; // ends around 9360s = 156.0 min on 162.4 min movie (96%)
            healthySb.AppendLine(i.ToString())
                .AppendLine($"{UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(sMs)} --> {UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(sMs + 2800)}")
                .AppendLine("Victorious Romans, lend your ears to Saturninus!")
                .AppendLine();
        }
        string healthyRaw = healthySb.ToString();
        var healthyVerdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(
            Wave4SemanticMediaAndHardwareService.ParseSrtCues(healthyRaw), healthyRaw, videoDurationSec: 9746.5);
        Assert.True(healthyVerdict.IsValidForSave);
        Assert.Equal("healthy", healthyVerdict.IssueCode);
    }

    [Theory]
    [InlineData(6000, "healthy")]
    [InlineData(6256, "fps_speed_drift")]
    [InlineData(6600, "wrong_work_or_cut")]
    public void RuntimeAuditDistinguishesPossibleSpeedDriftFromAnUnrelatedCut(int lastSecond, string expected)
    {
        var text = new StringBuilder();
        for (int i = 1; i <= 100; i++)
        {
            long end = i * lastSecond * 10L;
            text.AppendLine(i.ToString())
                .AppendLine($"{UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(end - 2000)} --> {UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(end)}")
                .AppendLine("Test dialogue.").AppendLine();
        }
        string raw = text.ToString();
        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(raw);
        var verdict = UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(cues, raw, 6000);
        Assert.Equal(expected, verdict.IssueCode);
        Assert.False(CinemaTiming.MeasureWithCoverage(cues.Select(c => c.StartMs), [], 6000).Reliable);
    }

    [Fact]
    public async Task UnverifiedDriftAllowsConversionWithBackupButLeavesCleanSrtAlone()
    {
        var folder = Directory.CreateTempSubdirectory("ucc-drift-");
        try
        {
            string path = Path.Combine(folder.FullName, "Movie.de.srt");
            string raw = "[Script Info]\n[Events]\n" + string.Join("\n", Enumerable.Range(1, 100).Select(i =>
            {
                var end = TimeSpan.FromMilliseconds(i * 62560);
                var start = end - TimeSpan.FromSeconds(2);
                return FormattableString.Invariant($"Dialogue: 0,{start:h\\:mm\\:ss\\.ff},{end:h\\:mm\\:ss\\.ff},Default,,0,0,0,,Test dialogue.");
            }));
            await File.WriteAllTextAsync(path, raw);
            var (clean, spam, format) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(raw);
            var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(clean);
            Assert.Equal(100, cues.Count);
            Assert.Equal("fps_speed_drift", UniversalSubtitleMatchAndSyncEngine.EvaluateSubtitleHealth(cues, clean, 6000).IssueCode);
            Assert.True(await CinemaAndSystemService.SaveUnalignedConversionAsync(path, clean, true, format, spam));
            Assert.Equal(raw, await File.ReadAllTextAsync(path + ".ucc_sub_bak"));
            Assert.Contains("01:44:14,000 --> 01:44:16,000", await File.ReadAllTextAsync(path));
            Assert.False(await CinemaAndSystemService.SaveUnalignedConversionAsync(path, clean, true, "srt", false));
            Assert.Single(folder.GetFiles("*.ucc_sub_bak*"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void NormalizeAndCleanSubtitleToSrt_ConvertsMicroDvdAndAss_AndStripsAdSpam()
    {
        string microDvd = """
            {1}{1}25.000
            {250}{325}Welcome to Rome.|Stand fast!
            {400}{480}getray.app - Watch free movies
            {500}{600}Hail Titus Andronicus!
            {750}{850}Bring forth the prisoners.
            {1000}{1120}Peace and honor to Rome.
            """;

        var (cleanSrt, hadSpam, fmt) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(microDvd, 23.976);
        Assert.Equal("microdvd", fmt);
        Assert.True(hadSpam);
        Assert.DoesNotContain("getray.app", cleanSrt, StringComparison.OrdinalIgnoreCase);

        var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanSrt);
        Assert.Equal(4, cues.Count);
        // Frame 250 at declared 25.000 fps = 10,000 ms
        Assert.Equal(10_000L, cues[0].StartMs);
        Assert.Contains("Welcome to Rome.\r\nStand fast!", cleanSrt);

        string assRaw = """
            [Script Info]
            Title: Episode 1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            Dialogue: 0,0:00:05.50,0:00:08.20,Default,,0,0,0,,{\i1}Previously on the series...{\i0}
            Dialogue: 0,0:00:10.00,0:00:13.00,Default,,0,0,0,,Support us on opensubtitles.org
            Dialogue: 0,0:00:15.25,0:00:18.40,Default,,0,0,0,,First line\NSecond line
            Dialogue: 0,0:00:21.00,0:00:24.00,Default,,0,0,0,,Let us begin!
            """;
        var (cleanAssSrt, assSpam, assFmt) = UniversalSubtitleMatchAndSyncEngine.NormalizeAndCleanSubtitleToSrt(assRaw);
        Assert.Equal("ass", assFmt);
        Assert.True(assSpam);
        var assCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(cleanAssSrt);
        Assert.Equal(3, assCues.Count);
        Assert.Equal(5_500L, assCues[0].StartMs);
        Assert.DoesNotContain(@"{\i1}", cleanAssSrt);
    }

    [Fact]
    public void ExtractBestSubtitleFromZipBytes_SelectsExactTvEpisodeFromSeasonPack()
    {
        using var zipMs = new MemoryStream();
        using (var za = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            void AddEntry(string name, string line)
            {
                var e = za.CreateEntry(name);
                using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
                sw.WriteLine("1\n00:00:10,000 --> 00:00:14,000\n" + line + "\n\n2\n00:00:20,000 --> 00:00:24,000\nSecond cue\n\n3\n00:00:30,000 --> 00:00:34,000\nThird cue\n");
            }

            AddEntry("Show.S01E01.de.srt", "Wrong Episode One");
            AddEntry("Show.S01E04.Forced.de.srt", "Wrong Forced Track");
            AddEntry("Show.S01E04.de.srt", "Exact Episode Four Dialogue!");
            AddEntry("Show.S01E05.de.srt", "Wrong Episode Five");
        }

        string? picked = UniversalSubtitleMatchAndSyncEngine.ExtractBestSubtitleFromZipBytes(
            zipMs.ToArray(),
            "de",
            (bytes, _) => Encoding.UTF8.GetString(bytes),
            targetSeason: 1,
            targetEpisode: 4);

        Assert.NotNull(picked);
        Assert.Contains("Exact Episode Four Dialogue!", picked);
        Assert.DoesNotContain("Wrong Episode One", picked);
        Assert.DoesNotContain("Wrong Forced Track", picked);
    }

    [Fact]
    public void SolveLinearSubtitleSync_RecoversPal25ToBluRay23976StretchAndOffset()
    {
        // Reference video is BluRay 23.976 fps, while the downloaded DVD subtitle was authored at PAL 25.000 fps
        // and starts 1,500 ms early: true video timestamp = round(palCueMs * (25 / 23.976023976)) + 1500
        double expectedScale = 25.0 / (24000.0 / 1001.0); // ~1.042709376
        const int expectedOffsetMs = 1500;

        var palSrtSb = new StringBuilder();
        var trueVideoOnsets = new List<long>();
        for (int i = 1; i <= 60; i++)
        {
            long palStartMs = i * 90_000L; // spans 1.5m .. 90m
            long bluRayMs = (long)Math.Round(palStartMs * expectedScale) + expectedOffsetMs;
            trueVideoOnsets.Add(bluRayMs);

            palSrtSb.AppendLine(i.ToString())
                .AppendLine($"{UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(palStartMs)} --> {UniversalSubtitleMatchAndSyncEngine.FormatSrtMs(palStartMs + 2400)}")
                .AppendLine($"Dialogue anchor line number {i}")
                .AppendLine();
        }

        var palCues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(palSrtSb.ToString());
        var sol = UniversalSubtitleMatchAndSyncEngine.SolveLinearSubtitleSync(trueVideoOnsets, palCues);

        Assert.True(sol.HasChange);
        Assert.InRange(sol.Scale, expectedScale - 0.0002, expectedScale + 0.0002);
        Assert.InRange(sol.OffsetMs, expectedOffsetMs - 100, expectedOffsetMs + 100);
        Assert.True(sol.Confidence >= 0.9);
    }

    [Fact]
    public async Task TranslateVerifiedSrtCues_Preserves100PercentExactTimestamps()
    {
        string enSrt = """
            1
            00:00:45,123 --> 00:00:48,987
            Hail Rome, victorious in thy mourning weeds!

            2
            02:36:12,450 --> 02:36:16,890
            Bear him Pick-axe and Spade, and bury him cleanly.
            """;

        var (deSrt, prov, count) = await UniversalSubtitleMatchAndSyncEngine.TranslateVerifiedSrtCuesPreservingExactTimestampsAsync(
            enSrt,
            "en",
            "de",
            "German",
            (slice, _, _, _) => Task.FromResult<IReadOnlyList<string>?>(
                slice.Select(s => "[DE] " + s).ToList()));

        Assert.Equal("Cloud Turbo AI Exact-Timed", prov);
        Assert.Equal(2, count);
        Assert.Contains("00:00:45,123 --> 00:00:48,987", deSrt);
        Assert.Contains("02:36:12,450 --> 02:36:16,890", deSrt);
        Assert.Contains("[DE] Hail Rome", deSrt);
    }

    [Fact]
    public void CleanMusicTrackMetadataAndVocalOnsetSolver_HandleYtMusicVideosCleanly()
    {
        var (artist, title, baseNoFeat) = Wave4SemanticMediaAndHardwareService.CleanMusicTrackMetadataForLyrics(
            "The Weeknd - Topic",
            "01 - The Weeknd - Blinding Lights (feat. Rosalía) (Official Music Video) [4K Remaster].mp3");

        Assert.Equal("The Weeknd", artist);
        Assert.Equal("Blinding Lights (feat. Rosalía)", title);
        Assert.Equal("Blinding Lights", baseNoFeat);

        // Studio LRC starts vocals at 13.50s, while the YouTube Music Video has a +14.20s cinematic intro (vocals enter at 27.70s)
        var studioLrc = new List<LyricsLineDto>
        {
            new(13.50, "Yeah, I've been tryna call"),
            new(19.10, "I've been on my own for long enough"),
            new(24.80, "Maybe you can show me how to love, maybe"),
            new(30.40, "I'm going through withdrawals"),
            new(36.00, "You don't even have to do too much")
        };
        var videoAudioVocalOnsetsMs = studioLrc
            .Select(l => (long)Math.Round(l.TimeSec * 1000.0) + 14_200L)
            .ToList();

        int solvedOffsetMs = Wave4SemanticMediaAndHardwareService.SolveLrcVocalOnsetOffsetMs(videoAudioVocalOnsetsMs, studioLrc);
        Assert.InRange(solvedOffsetMs, 14_050, 14_350);
    }
}
