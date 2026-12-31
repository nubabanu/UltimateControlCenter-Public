using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class Wave4SemanticMediaAndHardwareTests
{
    [Fact]
    public async Task TrilingualSemanticSearch_MatchesTurkishCoopPuzzleAndExcludesNegatedHorror()
    {
        var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
        var corpus = new List<SemanticCatalogDoc>
        {
            new()
            {
                Key = "game:portal2",
                Domain = "game",
                Id = "portal2",
                Title = "Portal 2",
                Subtitle = "Puzzle • Co-Op",
                PassageText = "Portal 2. Two player co-op logic brain puzzle adventure.",
                TargetTab = "tab-games",
                QualityBoost = 0.99,
                ContentHash = 1,
                NormalizedTokens = new[] { "portal", "two", "player", "coop", "co-op", "logic", "brain", "puzzle", "adventure" }
            },
            new()
            {
                Key = "game:phasmo",
                Domain = "game",
                Id = "phasmo",
                Title = "Phasmophobia",
                Subtitle = "Horror • Co-Op",
                PassageText = "Phasmophobia. Terrifying scary survival horror ghost co-op.",
                TargetTab = "tab-games",
                QualityBoost = 0.90,
                ContentHash = 2,
                NormalizedTokens = new[] { "phasmophobia", "terrifying", "scary", "survival", "horror", "ghost", "coop", "co-op", "puzzle" }
            },
            new()
            {
                Key = "guide:mpo",
                Domain = "guide",
                Id = "windows_mpo",
                Title = "Windows MPO Glitch & HDR Stutter Fix",
                Subtitle = "OS & Kernel",
                PassageText = "Eliminates black screen flash, VRR stutter, and HDR tearing.",
                TargetTab = "tab-system",
                QualityBoost = 0.95,
                ContentHash = 3,
                NormalizedTokens = new[] { "windows", "mpo", "black", "screen", "stutter", "hdr", "tearing", "vrr" }
            }
        };

        // 1) Turkish query with negation: "korku olmayan eşli bulmaca oyunu" -> Portal 2 matched, Phasmophobia excluded!
        var trJson = JsonSerializer.SerializeToElement(await svc.SearchUniversalSemanticAsync("korku olmayan eşli bulmaca oyunu", "game", 10, corpus));
        Assert.True(trJson.GetProperty("ok").GetBoolean());
        var trHits = trJson.GetProperty("hits").EnumerateArray().ToList();
        Assert.Contains(trHits, h => h.GetProperty("id").GetString() == "portal2");
        Assert.DoesNotContain(trHits, h => h.GetProperty("id").GetString() == "phasmo");

        // 2) German troubleshooting query: "ruckeln schwarzer bildschirm hdr" -> Windows MPO Glitch & HDR Stutter Fix!
        var deJson = JsonSerializer.SerializeToElement(await svc.SearchUniversalSemanticAsync("ruckeln schwarzer bildschirm hdr", "all", 10, corpus));
        var deHits = deJson.GetProperty("hits").EnumerateArray().ToList();
        Assert.NotEmpty(deHits);
        Assert.Equal("windows_mpo", deHits[0].GetProperty("id").GetString());
    }

    [Fact]
    public void SimdCosineDotProduct_NormalizesToUnitLength()
    {
        float[] v = new float[384];
        for (int i = 0; i < v.Length; i++) v[i] = (i % 7) - 3.0f;
        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(v);
        float selfCos = Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(v, v);
        Assert.InRange(selfCos, 0.9999f, 1.0001f);
    }

    [Fact]
    public async Task SubtitleVoiceDriftAligner_EstimatesExactDriftAndRollsBackCleanly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_w4_sub_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string srtPath = Path.Combine(tempDir, "TestFilm.tr.srt");
            string originalSrt =
@"1
00:00:02,000 --> 00:00:04,000
[Music playing]

2
00:00:10,000 --> 00:00:12,500
Merhaba dostum, hazır mısın?

3
00:00:18,500 --> 00:00:21,000
Kapıyı hemen açmamız gerekiyor!

4
00:00:27,000 --> 00:00:30,000
Dikkatli ol, içeride biri var.
";
            await File.WriteAllTextAsync(srtPath, originalSrt, new UTF8Encoding(false));

            var cues = Wave4SemanticMediaAndHardwareService.ParseSrtCues(originalSrt);
            Assert.Equal(4, cues.Count);
            Assert.False(cues[0].IsSpokenDialogue);
            Assert.True(cues[1].IsSpokenDialogue);

            // Simulated speech onsets occurring +1500 ms later in audio stream (11.5s, 20.0s, 28.5s)
            var onsetsMs = new long[] { 1500, 11500, 20000, 28500 };
            int estDrift = Wave4SemanticMediaAndHardwareService.EstimateSpeechDriftOffsetMs(onsetsMs, cues);
            Assert.InRange(estDrift, 1450, 1550);

            var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
            string fakeVid = Path.Combine(tempDir, "TestFilm.mkv");
            await File.WriteAllTextAsync(fakeVid, "stub");

            var plan = JsonSerializer.SerializeToElement(await svc.AutoAlignSubtitleAsync(fakeVid, srtPath, manualShiftMs: 1500));
            Assert.True(plan.GetProperty("ok").GetBoolean());
            Assert.Equal(originalSrt, await File.ReadAllTextAsync(srtPath));
            var applyRes = JsonSerializer.SerializeToElement(await svc.AutoAlignSubtitleAsync(fakeVid, srtPath, manualShiftMs: 1500, dryRun: false,reviewId:plan.GetProperty("reviewId").GetString()));
            Assert.True(applyRes.GetProperty("ok").GetBoolean());
            string shiftedText = await File.ReadAllTextAsync(srtPath);
            Assert.Contains("00:00:11,500 --> 00:00:14,000", shiftedText);

            var rbRes = JsonSerializer.SerializeToElement(svc.RollbackAlignedSubtitle(srtPath));
            Assert.True(rbRes.GetProperty("ok").GetBoolean());
            Assert.Equal(originalSrt, await File.ReadAllTextAsync(srtPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MpvWatchTrackerLua_SupportsBilingualSecondarySidAutoSelection()
    {
        var (luaPath, _) = CinemaAndSystemService.EnsureMpvWatchTrackerScript();
        Assert.True(File.Exists(luaPath));
        string lua = File.ReadAllText(luaPath);
        Assert.Contains("ucc_sec_slang", lua);
        Assert.Contains("secondary-sid", lua);
        Assert.Contains("secondary-sub-pos", lua);
    }

    [Fact]
    public async Task KaraokeLyricsParser_HandlesMultiTimestampLrcAndLocalSidecarOffline()
    {
        string lrc =
@"[ti:Test Song]
[offset:0]
[00:08.50]First verse begins
[00:15.20][00:42.80]Repeating chorus hook
[00:24.00]Second verse line";

        var parsed = Wave4SemanticMediaAndHardwareService.ParseLrcLines(lrc);
        Assert.Equal(4, parsed.Count);
        Assert.Equal(8.5, parsed[0].TimeSec, 2);
        Assert.Equal(15.2, parsed[1].TimeSec, 2);
        Assert.Equal(24.0, parsed[2].TimeSec, 2);
        Assert.Equal(42.8, parsed[3].TimeSec, 2);
        Assert.Equal("Repeating chorus hook", parsed[3].Text);

        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_w4_lrc_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string flac = Path.Combine(tempDir, "Track01.flac");
            await File.WriteAllTextAsync(flac, "audio");
            await File.WriteAllTextAsync(Path.ChangeExtension(flac, ".lrc"), lrc, Encoding.UTF8);

            var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
            var res = JsonSerializer.SerializeToElement(await svc.GetSyncedLyricsAsync("Artist", "Track01", null, 180, flac));
            Assert.True(res.GetProperty("ok").GetBoolean());
            Assert.Equal("local_lrc_sidecar", res.GetProperty("source").GetString());
            Assert.True(res.GetProperty("synced").GetBoolean());
            Assert.Equal(4, res.GetProperty("lines").GetArrayLength());
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AutoEqHarmanCatalog_ContainsOver150HeadsetsAndComputesSafePreamp()
    {
        var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
        var profiles = svc.LoadAutoEqProfiles();
        Assert.True(profiles.Count >= 150, $"Expected >=150 AutoEq Harman profiles, got {profiles.Count}");

        Assert.Contains(profiles, p => p.Id == "beyerdynamic-mmx-330-pro");
        Assert.Contains(profiles, p => p.Id == "beyerdynamic-dt-990-pro-250");
        Assert.Contains(profiles, p => p.Id == "razer-blackshark-v2");
        Assert.Contains(profiles, p => p.Id == "hyperx-cloud-alpha");
        Assert.Contains(profiles, p => p.Id == "audeze-maxwell");

        var mmx = profiles.First(p => p.Id == "beyerdynamic-mmx-330-pro");
        string eqTxt = Wave4SemanticMediaAndHardwareService.BuildAutoEqParametricText(mmx, bassDeltaDb: 3.0, trebleDeltaDb: -1.0, includeHeSuVi: true);
        // Original LSC +5.5 dB + 3.0 dB = +8.5 dB -> safe anti-clipping preamp must be <= -8.9 dB
        Assert.Contains("Preamp: -8.9 dB", eqTxt);
        Assert.Contains("Filter 1: ON LSC Fc 105 Hz Gain 8.5 dB", eqTxt);
        Assert.Contains("Include: hesuvi-cinematic.txt", eqTxt);
    }

    [Fact]
    public void DlssAndUltrawide_EnforceAntiCheatBlockAndRollbackSinglePlayerCleanly()
    {
        var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());

        // 1) Anti-cheat game hard-blocked by title & by EAC folder marker
        string acDir = Path.Combine(Path.GetTempPath(), "ucc_w4_ac_" + Guid.NewGuid().ToString("N")[..8]);
        string spDir = Path.Combine(Path.GetTempPath(), "ucc_w4_sp_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(acDir);
        Directory.CreateDirectory(spDir);
        try
        {
            File.WriteAllText(Path.Combine(acDir, "EasyAntiCheat_EOS_Setup.exe"), "eac");
            var blockRes = JsonSerializer.SerializeToElement(svc.ApplyGameDlssPresetOrSwap("Some Online Game", acDir, "K"));
            Assert.False(blockRes.GetProperty("ok").GetBoolean());
            Assert.True(blockRes.GetProperty("antiCheatBlocked").GetBoolean());

            var valBlock = Wave4SemanticMediaAndHardwareService.DetectAntiCheatProtection("VALORANT", spDir);
            Assert.True(valBlock.IsProtected);

            // 2) Single-player DLSS Preset K apply + rollback (zero fake nvngx.ini written; real OptiScaler.ini [DLSS] patch + byte-for-byte rollback)
            string fakeDlss = Path.Combine(spDir, "nvngx_dlss.dll");
            File.WriteAllText(fakeDlss, "original-dlss-binary");
            var preOptiAttempt = JsonSerializer.SerializeToElement(svc.ApplyGameDlssPresetOrSwap("Cyberpunk 2077", spDir, "K"));
            Assert.False(File.Exists(Path.Combine(spDir, "nvngx.ini")));
            if (!preOptiAttempt.GetProperty("nvapiApplied").GetBoolean())
                Assert.False(preOptiAttempt.GetProperty("ok").GetBoolean());

            string optiIniPath = Path.Combine(spDir, "OptiScaler.ini");
            string origOptiIni = "[Upscalers]\r\nDx12Upscaler=auto\r\n\r\n[DLSS]\r\nEnabled=true\r\nRenderPresetOverride=false\r\n";
            File.WriteAllText(optiIniPath, origOptiIni);

            var dlssApply = JsonSerializer.SerializeToElement(svc.ApplyGameDlssPresetOrSwap("Cyberpunk 2077", spDir, "K"));
            Assert.True(dlssApply.GetProperty("ok").GetBoolean());
            Assert.True(dlssApply.GetProperty("optiScalerApplied").GetBoolean());
            string patchedOpti = File.ReadAllText(optiIniPath);
            Assert.Contains("RenderPresetOverride=true", patchedOpti);
            Assert.Contains("RenderPresetForAll=11", patchedOpti);
            Assert.True(File.Exists(Path.Combine(spDir, "ucc-dlss-preset.json")));

            var dlssRb = JsonSerializer.SerializeToElement(svc.RollbackGameDlss("Cyberpunk 2077", spDir));
            Assert.True(dlssRb.GetProperty("ok").GetBoolean());
            Assert.Equal(origOptiIni, File.ReadAllText(optiIniPath));
            Assert.False(File.Exists(Path.Combine(spDir, "ucc-dlss-preset.json")));

            // 3) Single-player 21:9 3440x1440 Ultrawide Hor+ FOV apply + byte-for-byte rollback
            string ueCfgDir = Path.Combine(spDir, "Saved", "Config", "WindowsNoEditor");
            Directory.CreateDirectory(ueCfgDir);
            string origEngineIni = "[Core.System]\r\nPaths=../../../Engine/Content\r\n";
            string origGusIni = "[/Script/Engine.GameUserSettings]\r\nResolutionSizeX=1920\r\nResolutionSizeY=1080\r\n";
            File.WriteAllText(Path.Combine(ueCfgDir, "Engine.ini"), origEngineIni);
            File.WriteAllText(Path.Combine(ueCfgDir, "GameUserSettings.ini"), origGusIni);

            var uwApply = JsonSerializer.SerializeToElement(svc.ApplyGameUltrawideFix("SinglePlayerUE5", spDir, 3440, 1440, ueCfgDir));
            Assert.True(uwApply.GetProperty("ok").GetBoolean());
            Assert.Contains("AspectRatio_MaintainYFOV", File.ReadAllText(Path.Combine(ueCfgDir, "Engine.ini")));
            Assert.Contains("ResolutionSizeX=3440", File.ReadAllText(Path.Combine(ueCfgDir, "GameUserSettings.ini")));

            var uwRb = JsonSerializer.SerializeToElement(svc.RollbackGameUltrawideFix("SinglePlayerUE5", spDir, ueCfgDir));
            Assert.True(uwRb.GetProperty("ok").GetBoolean());
            Assert.Equal(origEngineIni, File.ReadAllText(Path.Combine(ueCfgDir, "Engine.ini")));
            Assert.Equal(origGusIni, File.ReadAllText(Path.Combine(ueCfgDir, "GameUserSettings.ini")));
        }
        finally
        {
            try { Directory.Delete(acDir, recursive: true); } catch { }
            try { Directory.Delete(spDir, recursive: true); } catch { }
        }
    }
}
