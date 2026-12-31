using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class TrophyChimeAndAudioTests
{
    [Theory]
    [InlineData("ps5")]
    [InlineData("xbox")]
    [InlineData("arcade")]
    public void SynthesizeChimeSamples_ProducesValidNonClippingWaveform(string style)
    {
        var (samples, peak, rms, dur) = AchievementPopupOverlayService.SynthesizeChimeSamples(style, 70, 48000);

        Assert.NotEmpty(samples);
        Assert.True(dur >= 0.5 && dur <= 2.0, $"Unexpected duration {dur}s for style {style}");
        Assert.False(double.IsNaN(peak) || double.IsInfinity(peak));
        Assert.InRange(peak, 0.05, 0.96);
        Assert.True(rms > 0.01, $"RMS too quiet ({rms}) for style {style}");
        Assert.All(samples, s => Assert.False(double.IsNaN(s) || double.IsInfinity(s)));
    }

    [Fact]
    public void SynthesizeChimeSamples_SilentOrZeroVolume_ReturnsEmpty()
    {
        var (samples1, peak1, rms1, dur1) = AchievementPopupOverlayService.SynthesizeChimeSamples("silent", 80, 48000);
        Assert.Empty(samples1);
        Assert.Equal(0.0, peak1);
        Assert.Equal(0.0, rms1);
        Assert.Equal(0.0, dur1);

        var (samples2, peak2, _, _) = AchievementPopupOverlayService.SynthesizeChimeSamples("ps5", 0, 48000);
        Assert.Empty(samples2);
        Assert.Equal(0.0, peak2);
    }

    [Fact]
    public void LiveHardware_SilentWasapiMixFormatSelfTest_Passes()
    {
        var res = AchievementPopupOverlayService.RunSilentWasapiSelfTest();
        Assert.True(res.Ok, $"Live WASAPI Shared MixFormat self-test failed: {res.Error}");
        Assert.True(res.ActiveEndpoints > 0, "Expected at least 1 active Windows render endpoint.");
        Assert.False(string.IsNullOrWhiteSpace(res.DeviceName));
    }

    [Fact]
    public void DiscordVoiceParser_ExtractsMediaEngineStoreFieldsAccurately()
    {
        const string sample = """
            garbage_prefix {"default":{"mode":"VOICE_ACTIVITY","modeOptions":{"threshold":-60,"autoThreshold":true},"mute":false,"deaf":false,"echoCancellation":true,"noiseSuppression":false,"automaticGainControl":true,"noiseCancellation":true,"inputVolume":100,"inputDeviceId":"default","bypassSystemInputProcessing":true,"activeInputProfile":"STUDIO"}} trailing_bytes
            """;
        var snap = AudioAndMicService.ParseDiscordMediaEngineSnapshot(sample);
        Assert.True(snap.Parsed);
        Assert.Equal("default", snap.InputDeviceId);
        Assert.Equal(100, snap.InputVolume);
        Assert.False(snap.Mute);
        Assert.False(snap.Deaf);
        Assert.Equal("VOICE_ACTIVITY", snap.Mode);
        Assert.Equal("STUDIO", snap.ActiveInputProfile);
        Assert.True(snap.BypassSystemInputProcessing);
        Assert.True(snap.NoiseCancellation);
        Assert.True(snap.AutomaticGainControl);
        Assert.True(snap.EchoCancellation);
    }

    [Fact]
    public void DiscordSettingsPatcher_SwitchesExperimentalToStandardWhilePreservingOtherKeys()
    {
        const string orig = """
            {
              "IS_MAXIMIZED": true,
              "audioSubsystem": "experimental",
              "enableHardwareAcceleration": true
            }
            """;
        var (ok, prev, updated, err) = AudioAndMicService.PatchDiscordAudioSubsystemJson(orig, "standard");
        Assert.True(ok, err);
        Assert.Equal("experimental", prev);
        Assert.Contains("\"audioSubsystem\": \"standard\"", updated);
        Assert.Contains("\"IS_MAXIMIZED\": true", updated);
        Assert.Contains("\"enableHardwareAcceleration\": true", updated);
    }

    [Fact]
    public void DiscordVoiceHealth_CatchesExperimentalSubsystemBypassApoAndDoubleGate()
    {
        var media = new AudioAndMicService.DiscordMediaEngineSnapshot
        {
            Parsed = true,
            InputDeviceId = "default",
            InputVolume = 100,
            Mode = "VOICE_ACTIVITY",
            ActiveInputProfile = "STUDIO",
            BypassSystemInputProcessing = true,
            NoiseCancellation = true
        };

        // 1. Pinned Experimental (AutomaticAudioSubsystem=false) + Bypass APO (with EqAPO hooked) + Double Noise Gate (RNNoise + Krisp)
        media.AutomaticAudioSubsystem = false;
        var bad = AudioAndMicService.EvaluateDiscordVoiceHealth(
            installed: true, isRunning: true, clientName: "Discord", settingsPath: @"C:\fake\settings.json",
            audioSubsystem: "experimental", media: media, eqApoHookedCapture: true, rnnoiseEnabled: true,
            activeCaptureIds: new[] { "{0.0.1.00000000}.{abc}" });
        Assert.Equal("warn", bad.Status);
        Assert.Contains(bad.Issues, i => i.Id == "discord_audio_subsystem");
        Assert.Contains(bad.Issues, i => i.Id == "discord_bypass_eq_apo" && i.Detail.Contains("Custom"));
        Assert.Contains(bad.Issues, i => i.Id == "discord_double_noise_gate");
        Assert.Equal("fix_discord_audio_subsystem", bad.PrimaryFixAction);

        // 1b. Modern Discord Automatic Audio Subsystem (automaticAudioSubsystem=true) -> must NOT false-alarm on experimental!
        media.AutomaticAudioSubsystem = true;
        media.BypassSystemInputProcessing = false;
        var autoOk = AudioAndMicService.EvaluateDiscordVoiceHealth(
            installed: true, isRunning: true, clientName: "Discord", settingsPath: @"C:\fake\settings.json",
            audioSubsystem: "experimental", media: media, eqApoHookedCapture: true, rnnoiseEnabled: false,
            activeCaptureIds: new[] { "{0.0.1.00000000}.{abc}" });
        Assert.Equal("pass", autoOk.Status);
        Assert.Empty(autoOk.Issues);
        Assert.Contains("Automatic (experimental)", autoOk.Summary);

        // 2. Clean healthy config (standard subsystem, Bypass OFF, RNNoise OFF)
        media.AutomaticAudioSubsystem = false;
        media.BypassSystemInputProcessing = false;
        var good = AudioAndMicService.EvaluateDiscordVoiceHealth(
            installed: true, isRunning: true, clientName: "Discord", settingsPath: @"C:\fake\settings.json",
            audioSubsystem: "standard", media: media, eqApoHookedCapture: true, rnnoiseEnabled: false,
            activeCaptureIds: new[] { "{0.0.1.00000000}.{abc}" });
        Assert.Equal("pass", good.Status);
        Assert.Empty(good.Issues);

        // 3. Disconnected custom inputDeviceId -> fail
        media.InputDeviceId = "{0.0.1.00000000}.{dead-mic-guid}";
        var stale = AudioAndMicService.EvaluateDiscordVoiceHealth(
            installed: true, isRunning: true, clientName: "Discord", settingsPath: @"C:\fake\settings.json",
            audioSubsystem: "standard", media: media, eqApoHookedCapture: false, rnnoiseEnabled: false,
            activeCaptureIds: new[] { "{0.0.1.00000000}.{live-mic-guid}" });
        Assert.Equal("fail", stale.Status);
        Assert.Contains(stale.Issues, i => i.Id == "discord_stale_input_device");
    }

    [Fact]
    public void SnappyDecompress_DecodesLiteralsAndBackreferenceCopiesCleanly()
    {
        // Snappy-encoded "ABCDABCDABCD" (uncomp len=12, 4-byte literal "ABCD", 1-byte copy len=8 offset=4)
        // Literal tag: ((4-1) << 2) | 0 = 0x0C; Copy-1 tag: ((8-4) << 2) | 1 = 0x11, offset=0x04
        byte[] compressed = { 0x0C, 0x0C, (byte)'A', (byte)'B', (byte)'C', (byte)'D', 0x11, 0x04 };
        byte[]? raw = AudioAndMicService.SnappyDecompress(compressed);
        Assert.NotNull(raw);
        Assert.Equal("ABCDABCDABCD", System.Text.Encoding.ASCII.GetString(raw!));
    }

    [Fact]
    public void RealtekJackHealth_DetectsRearPinkHijackedBySurround51()
    {
        var jacks = new List<AudioAndMicService.RealtekJackEntry>
        {
            new() { EndpointId = "{r1}", EndpointName = "Lautsprecher (Realtek(R) Audio)", Flow = "Render", IsDefault = true, GeoLocation = "Rear", ColorHex = "#00FF00", ColorName = "Green", ChannelMapping = 0x3, ChannelRole = "Front L/R Out", IsConnected = true },
            new() { EndpointId = "{r1}", EndpointName = "Lautsprecher (Realtek(R) Audio)", Flow = "Render", IsDefault = true, GeoLocation = "Rear", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0xC, ChannelRole = "Center / Subwoofer Out", IsConnected = true },
            new() { EndpointId = "{c1}", EndpointName = "Mikrofon (Realtek(R) Audio)", Flow = "Capture", IsDefault = true, GeoLocation = "Front", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Mic / Line In", IsConnected = true }
        };

        var report = AudioAndMicService.EvaluateRealtekJackHealth(jacks, realtekConsoleInstalled: true, defaultCaptureId: "{c1}", defaultCaptureName: "Mikrofon (Realtek(R) Audio)");
        Assert.True(report.HasRealtekAnalog);
        Assert.Equal("fail", report.Status);
        Assert.Contains(report.Issues, i => i.Id == "realtek_pink_jack_hijacked");
        Assert.Equal("open_realtek_audio_console", report.PrimaryFixAction);
    }

    [Fact]
    public void RealtekJackHealth_DetectsFrontPinkDefaultWhenRearPinkConnected()
    {
        var jacks = new List<AudioAndMicService.RealtekJackEntry>
        {
            new() { EndpointId = "{r1}", EndpointName = "Lautsprecher (Realtek(R) Audio)", Flow = "Render", IsDefault = true, GeoLocation = "Rear", ColorHex = "#00FF00", ColorName = "Green", ChannelMapping = 0x3, ChannelRole = "Front L/R Out", IsConnected = true },
            new() { EndpointId = "{c_rear}", EndpointName = "Mic in at rear panel (Pink) (Realtek(R) Audio)", Flow = "Capture", IsDefault = false, GeoLocation = "Rear", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Mic / Line In", IsConnected = true },
            new() { EndpointId = "{c_front}", EndpointName = "Mic in at front panel (Pink) (Realtek(R) Audio)", Flow = "Capture", IsDefault = true, GeoLocation = "Front", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Mic / Line In", IsConnected = true }
        };

        var report = AudioAndMicService.EvaluateRealtekJackHealth(jacks, realtekConsoleInstalled: true, defaultCaptureId: "{c_front}", defaultCaptureName: "Mic in at front panel (Pink) (Realtek(R) Audio)");
        Assert.Equal("warn", report.Status);
        Assert.Contains(report.Issues, i => i.Id == "realtek_front_mic_default_while_rear_plugged");
        Assert.Equal("switch_default_mic_rear_pink", report.PrimaryFixAction);
        Assert.Equal("{c_rear}", report.SuggestedMicId);
    }

    [Fact]
    public void RealtekJackHealth_ReportsHealthyWhenRearPinkIsDefaultMicAndStereoRearGreen()
    {
        var jacks = new List<AudioAndMicService.RealtekJackEntry>
        {
            new() { EndpointId = "{r1}", EndpointName = "Lautsprecher (Realtek(R) Audio)", Flow = "Render", IsDefault = true, GeoLocation = "Rear", ColorHex = "#00FF00", ColorName = "Green", ChannelMapping = 0x3, ChannelRole = "Front L/R Out", IsConnected = true },
            new() { EndpointId = "{r1}", EndpointName = "Lautsprecher (Realtek(R) Audio)", Flow = "Render", IsDefault = true, GeoLocation = "Rear", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Unused / Reassigned", IsConnected = true },
            new() { EndpointId = "{c_rear}", EndpointName = "Mic in at rear panel (Pink) (Realtek(R) Audio)", Flow = "Capture", IsDefault = true, GeoLocation = "Rear", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Mic / Line In", IsConnected = true },
            new() { EndpointId = "{c_front}", EndpointName = "Mic in at front panel (Pink) (Realtek(R) Audio)", Flow = "Capture", IsDefault = false, GeoLocation = "Front", ColorHex = "#FF80C0", ColorName = "Pink", ChannelMapping = 0x0, ChannelRole = "Mic / Line In", IsConnected = true }
        };

        var report = AudioAndMicService.EvaluateRealtekJackHealth(jacks, realtekConsoleInstalled: true, defaultCaptureId: "{c_rear}", defaultCaptureName: "Mic in at rear panel (Pink) (Realtek(R) Audio)");
        Assert.Equal("pass", report.Status);
        Assert.Empty(report.Issues);
        Assert.Contains("no 5.1/7.1 pink-mic hijack", report.Summary, StringComparison.OrdinalIgnoreCase);

        // Non-Realtek / USB-only PC returns clean pass with HasRealtekAnalog=false
        var usbOnly = AudioAndMicService.EvaluateRealtekJackHealth(Array.Empty<AudioAndMicService.RealtekJackEntry>(), false, null, null);
        Assert.False(usbOnly.HasRealtekAnalog);
        Assert.Equal("pass", usbOnly.Status);
    }

    [Fact]
    public void RealtekJackColorClassifier_IdentifiesStandardCodecColors()
    {
        Assert.Equal("Pink", AudioAndMicService.ClassifyJackColorName(0xFF80C0));
        Assert.Equal("Pink", AudioAndMicService.ClassifyJackColorName(0xFF00FF));
        Assert.Equal("Green", AudioAndMicService.ClassifyJackColorName(0x00FF00));
        Assert.Equal("Blue", AudioAndMicService.ClassifyJackColorName(0x0000FF));
        Assert.Equal("Orange", AudioAndMicService.ClassifyJackColorName(0xFF8000));
    }

    [Fact]
    public void BoostMagnetTrackers_AppendsHighSpeedTrackersWithoutDuplicates()
    {
        string raw = "magnet:?xt=urn:btih:17D681D5C231640BDB9F826570387651634A995D&dn=The+Wrestler&tr=udp%3A%2F%2Ftracker.opentrackr.org%3A1337%2Fannounce";
        string boosted = DownloadsTrackerService.BoostMagnetTrackers(raw, new[] { "udp://tracker.opentrackr.org:1337/announce", "udp://custom.tracker.example:6969/announce" });

        Assert.StartsWith("magnet:?xt=urn:btih:17D681D5C231640BDB9F826570387651634A995D", boosted);
        Assert.Contains("custom.tracker.example", boosted);
        Assert.Contains("open.stealth.si", boosted);
        Assert.Contains("exodus.desync.com", boosted);
        // Must NOT duplicate opentrackr UDP tracker
        int opentrackrUdpMatches = System.Text.RegularExpressions.Regex.Matches(boosted, @"udp%3A%2F%2Ftracker\.opentrackr\.org%3A1337%2Fannounce", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
        Assert.Equal(1, opentrackrUdpMatches);
        // Non-magnet URLs pass through unchanged
        Assert.Equal("https://example.com/file.zip", DownloadsTrackerService.BoostMagnetTrackers("https://example.com/file.zip"));
    }

    [Fact]
    public void ScoreTitleSearchRelevance_RanksTheWrestlerAbovePartialAndNonMatchingTitles()
    {
        int exactWithArticle = TasteDiscoveryAndSpaceService.ScoreTitleSearchRelevance("The Wrestler", "wrestler");
        int prefixTitle = TasteDiscoveryAndSpaceService.ScoreTitleSearchRelevance("Wrestler vs Monster", "wrestler");
        int wholeWord = TasteDiscoveryAndSpaceService.ScoreTitleSearchRelevance("The Masked Wrestler", "wrestler");
        int pluralSubstring = TasteDiscoveryAndSpaceService.ScoreTitleSearchRelevance("Pro Wrestlers vs Zombies", "wrestler");
        int unrelatedTitle = TasteDiscoveryAndSpaceService.ScoreTitleSearchRelevance("Bishôjo puroresu: Shitsurakuen", "wrestler");

        Assert.Equal(100, exactWithArticle);
        Assert.True(exactWithArticle > prefixTitle);
        Assert.True(prefixTitle > wholeWord);
        Assert.True(wholeWord > pluralSubstring);
        Assert.True(pluralSubstring > unrelatedTitle);
        Assert.Equal(0, unrelatedTitle);
    }

    [Fact]
    public void AnalyzeUccFirewallRules_DetectsOverridingInboundBlockRulesEvenWhenAllowExists()
    {
        var rules = new[]
        {
            @"v2.31|Action=Allow|Active=TRUE|Dir=In|Protocol=6|Profile=Private|App=C:\UCC\UltimateControlCenter.exe|Name=UCC Allow|",
            @"v2.31|Action=Block|Active=TRUE|Dir=In|Protocol=6|Profile=Public|App=C:\UCC\UltimateControlCenter.exe|Name=TCP Query User{1}|",
            @"v2.31|Action=Block|Active=TRUE|Dir=In|Protocol=17|Profile=Public|App=C:\UCC\UltimateControlCenter.exe|Name=UDP Query User{2}|",
            @"v2.31|Action=Block|Active=FALSE|Dir=In|Protocol=6|Profile=Public|App=C:\UCC\UltimateControlCenter.exe|Name=Disabled Block|",
            @"v2.31|Action=Block|Active=TRUE|Dir=In|Protocol=6|Profile=Public|App=C:\OtherApp\other.exe|Name=Unrelated|"
        };

        var (hasAllow, blockedInbound, totalMatching) = SystemCrashAndSelfDoctorService.AnalyzeUccFirewallRules(rules);
        Assert.True(hasAllow);
        Assert.Equal(2, blockedInbound);
        Assert.Equal(4, totalMatching);
    }

    [Fact]
    public void Win11FlipModelTweak_TargetsRealUserGpuPreferencesKeyAndPreservesFlags()
    {
        var flip = UserCustomizationAndRulesService.BuildDefaultTemplateTweaks()
            .Single(t => t.Id == "twk_win11_windowed_flip");

        Assert.Contains(@"DirectX\UserGpuPreferences", flip.CheckScript);
        Assert.Contains(@"DirectX\UserGpuPreferences", flip.ApplyScript);
        Assert.Contains(@"DirectX\UserGpuPreferences", flip.UndoScript);
        Assert.Contains("DirectXUserGlobalSettings", flip.CheckScript);
        Assert.Contains("DirectXUserGlobalSettings", flip.ApplyScript);
        Assert.DoesNotContain(@"DirectX\UserGlobalSettings", flip.CheckScript);
        Assert.DoesNotContain(@"DirectX\UserGlobalSettings", flip.ApplyScript);
        Assert.Contains("SwapEffectUpgradeEnable=1", flip.ApplyScript);
        Assert.Contains("SwapEffectUpgradeEnable=0", flip.UndoScript);
    }

    [Fact]
    public void WrapForWasapiMixFormat_PreservesWaveFormatExtensibleFor6ChAnd8ChTargets()
    {
        var ext6 = new NAudio.Wave.WaveFormatExtensible(48000, 32, 6);
        var plainFloat6 = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 6);
        var buf = new NAudio.Wave.BufferedWaveProvider(plainFloat6);

        var wrapped = NativeAudioRouterService.WrapForWasapiMixFormat(buf, ext6);
        Assert.Same(ext6, wrapped.WaveFormat);
        Assert.IsType<NAudio.Wave.WaveFormatExtensible>(wrapped.WaveFormat);
    }

    [Fact]
    public void Guardrail_AudioVolumeUnsubscribeNeverRunsInsideVolSubLock()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string audioSrc = File.ReadAllText(Path.Combine(repoRoot, "src", "Services", "AudioAndMicService.cs"));
        int idx = audioSrc.IndexOf("public void EnsureDefaultVolumeSubscription", StringComparison.Ordinal);
        Assert.True(idx > 0);
        string body = audioSrc.Substring(idx, Math.Min(2400, audioSrc.Length - idx));
        int lockIdx = body.IndexOf("lock (_volSubLock)", StringComparison.Ordinal);
        int unsubIdx = body.IndexOf("OnVolumeNotification -=", StringComparison.Ordinal);
        Assert.True(lockIdx > 0 && unsubIdx > lockIdx);
        // Must have closed the _volSubLock block BEFORE unsubscribing OnVolumeNotification (prevents CoreAudio AB-BA deadlock!)
        string between = body.Substring(lockIdx, unsubIdx - lockIdx);
        Assert.Contains("oldDev = _subscribedDefaultDev;", between);
        Assert.Contains("if (oldDev != null)", between);
    }

    [Fact]
    public void RealtekStereoGuard_Caps3JackBoardToStereoToProtectRearPinkMic()
    {
        var threeJackWithRearPink = new AudioAndMicService.RealtekJackHealthReport
        {
            HasRealtekAnalog = true,
            Jacks = new List<AudioAndMicService.RealtekJackEntry>
            {
                new() { GeoLocation = "Rear", ColorName = "Green", Flow = "Render", IsConnected = true, ChannelMapping = 0x3 },
                new() { GeoLocation = "Rear", ColorName = "Pink", Flow = "Capture", IsConnected = true, ChannelMapping = 0x0 }
            }
        };
        Assert.True(AudioAndMicService.ShouldCapRealtekToStereoToProtectRearPink(threeJackWithRearPink, "Lautsprecher (Realtek(R) Audio)"));
        Assert.False(AudioAndMicService.ShouldCapRealtekToStereoToProtectRearPink(threeJackWithRearPink, "Kopfhörer (Realtek(R) Audio)"));
        Assert.False(AudioAndMicService.ShouldCapRealtekToStereoToProtectRearPink(threeJackWithRearPink, "LG TV SSCR2 (AMD High Definition Audio)"));

        // 5-jack board with dedicated Rear Orange (Center/Sub) still allows discrete 5.1/7.1
        var fiveJackBoard = new AudioAndMicService.RealtekJackHealthReport
        {
            HasRealtekAnalog = true,
            Jacks = new List<AudioAndMicService.RealtekJackEntry>
            {
                new() { GeoLocation = "Rear", ColorName = "Green", Flow = "Render", IsConnected = true },
                new() { GeoLocation = "Rear", ColorName = "Orange", Flow = "Render", IsConnected = true },
                new() { GeoLocation = "Rear", ColorName = "Pink", Flow = "Capture", IsConnected = true }
            }
        };
        Assert.False(AudioAndMicService.ShouldCapRealtekToStereoToProtectRearPink(fiveJackBoard, "Lautsprecher (Realtek(R) Audio)"));
    }
}
