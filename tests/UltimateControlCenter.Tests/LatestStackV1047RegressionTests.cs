using System.Text.Json;
using NAudio.Wave;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class LatestStackV1047RegressionTests
{
    private sealed class SyntheticSampleSource : ISampleProvider
    {
        private readonly float[] _samples;
        private int _pos;
        public WaveFormat WaveFormat { get; }

        public SyntheticSampleSource(int sampleRate, int channels, float[] samples)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _samples = samples;
        }

        public int Read(Span<float> buffer)
        {
            int avail = Math.Max(0, _samples.Length - _pos);
            int toCopy = Math.Min(buffer.Length, avail);
            if (toCopy > 0)
            {
                _samples.AsSpan(_pos, toCopy).CopyTo(buffer);
                _pos += toCopy;
            }
            return toCopy;
        }
    }

    private sealed class SyntheticWaveSource : IWaveProvider
    {
        private readonly byte[] _bytes;
        private int _pos;
        public WaveFormat WaveFormat { get; }

        public SyntheticWaveSource(WaveFormat format, byte[] bytes)
        {
            WaveFormat = format;
            _bytes = bytes;
        }

        public int Read(Span<byte> buffer)
        {
            int avail = Math.Max(0, _bytes.Length - _pos);
            int toCopy = Math.Min(buffer.Length, avail);
            if (toCopy > 0)
            {
                _bytes.AsSpan(_pos, toCopy).CopyTo(buffer);
                _pos += toCopy;
            }
            return toCopy;
        }
    }

    [Fact]
    public void NAudio34_SpanDspProviders_DownmixResampleGainAndWrapMixFormatCleanly()
    {
        // 1. 7.1 (8ch) -> 2.0 Stereo ITU-R downmix via Span<float>
        float[] frame8Ch = { 0.4f, 0.2f, 0.2f, 0.1f, 0.1f, 0.2f, 0.05f, 0.1f };
        var src8 = new SyntheticSampleSource(48000, 8, frame8Ch);
        var downmixer = new NativeAudioRouterService.SmartChannelAdapter(src8, 2);

        Span<float> stereoOut = stackalloc float[2];
        int readStereo = downmixer.Read(stereoOut);
        Assert.Equal(2, readStereo);
        Assert.InRange(stereoOut[0], 0.65f, 0.75f);
        Assert.InRange(stereoOut[1], 0.50f, 0.62f);

        // 2. AdaptiveClockDriftSampleProvider + GainMuteMeterProvider via Span<float>
        float[] ramp = new float[2048];
        for (int i = 0; i < ramp.Length; i++)
            ramp[i] = MathF.Sin(i * 0.05f) * 0.5f;

        var stereoSrc = new SyntheticSampleSource(48000, 2, ramp);
        var drift = new NativeAudioRouterService.AdaptiveClockDriftSampleProvider(stereoSrc, () => 32.0, initialDelayMs: 0);
        var gainMeter = new NativeAudioRouterService.GainMuteMeterProvider(drift, gainPct: 150, muted: false);

        Span<float> processed = stackalloc float[256];
        int got = gainMeter.Read(processed);
        Assert.Equal(256, got);
        Assert.True(gainMeter.Peak > 0.4f && gainMeter.Peak <= 1.0f);

        gainMeter.Muted = true;
        int gotMuted = gainMeter.Read(processed);
        Assert.Equal(256, gotMuted);
        for (int i = 0; i < gotMuted; i++)
            Assert.Equal(0f, processed[i]);

        // 3. ExactMixFormatWaveProvider via Span<byte>
        byte[] rawBytes = { 1, 2, 3, 4, 5, 6, 7, 8 };
        var innerFmt = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        var extFmt = WaveFormat.CreateCustomFormat(WaveFormatEncoding.Extensible, 48000, 2, 48000 * 8, 8, 32);
        var innerWave = new SyntheticWaveSource(innerFmt, rawBytes);
        var wrapped = NativeAudioRouterService.WrapForWasapiMixFormat(innerWave, extFmt);

        Span<byte> outBytes = stackalloc byte[8];
        int bytesRead = wrapped.Read(outBytes);
        Assert.Equal(8, bytesRead);
        Assert.Equal(rawBytes, outBytes.ToArray());
    }

    [Fact]
    public void BgeM3_1024DimSimdNormalizationAndCosineSimilarity_AreExact()
    {
        float[] a = new float[1024];
        float[] b = new float[1024];
        float[] orthogonal = new float[1024];

        for (int i = 0; i < 512; i++)
        {
            a[i] = (i % 11) + 1.0f;
            b[i] = a[i] * 2.5f;
            orthogonal[512 + i] = (i % 7) + 1.0f;
        }

        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(a);
        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(b);
        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(orthogonal);

        Assert.InRange(Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(a, a), 0.9999f, 1.0001f);
        Assert.InRange(Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(a, b), 0.9999f, 1.0001f);
        Assert.InRange(Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(a, orthogonal), -0.0001f, 0.0001f);
    }

    [Fact]
    public async Task BgeM3_SemanticServiceStatusAndTrilingualSearch_Expose1024DimModelAndAccurateRanking()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AppVersionInfo.Version);

        using var svc = new Wave4SemanticMediaAndHardwareService(new ProcessRunner());
        var statusBefore = JsonSerializer.SerializeToElement(svc.GetStatus());
        Assert.True(statusBefore.GetProperty("ok").GetBoolean());
        string modelName = statusBefore.GetProperty("semantic").GetProperty("modelName").GetString() ?? "";
        Assert.Contains("BGE-M3", modelName, StringComparison.OrdinalIgnoreCase);

        var corpus = new List<SemanticCatalogDoc>
        {
            new()
            {
                Key = "game:it_takes_two",
                Domain = "game",
                Id = "it_takes_two",
                Title = "It Takes Two",
                Subtitle = "Split-Screen Couch Co-Op Adventure",
                PassageText = "Two-player cooperative split-screen adventure puzzle platformer for couples.",
                TargetTab = "tab-games",
                QualityBoost = 0.98,
                ContentHash = 101,
                NormalizedTokens = new[] { "takes", "two", "cooperative", "split", "screen", "couch", "coop", "couple", "adventure", "puzzle" }
            },
            new()
            {
                Key = "game:doom_eternal",
                Domain = "game",
                Id = "doom_eternal",
                Title = "DOOM Eternal",
                Subtitle = "Fast Solo Arena FPS",
                PassageText = "Singleplayer high-speed demon shooter heavy metal combat.",
                TargetTab = "tab-games",
                QualityBoost = 0.95,
                ContentHash = 102,
                NormalizedTokens = new[] { "doom", "eternal", "singleplayer", "demon", "shooter", "fps", "combat" }
            }
        };

        var res = JsonSerializer.SerializeToElement(await svc.SearchUniversalSemanticAsync(
            "eşimle kanepede oynayacak iki kişilik eşli macera oyunu",
            "game",
            5,
            corpus));

        Assert.True(res.GetProperty("ok").GetBoolean());
        var hits = res.GetProperty("hits").EnumerateArray().ToList();
        Assert.NotEmpty(hits);
        Assert.Equal("it_takes_two", hits[0].GetProperty("id").GetString());
    }

    [Fact]
    public void CompanionSetup_OpenRgbAndAudioAnalyzerVersions_NeverReportZeroPlaceholderWhenInstalled()
    {
        var runner = new ProcessRunner();
        var companions = new CompanionSetupService(runner);
        var stateJson = JsonSerializer.SerializeToElement(companions.GetCompanionsState(forceRefresh: true));
        Assert.True(stateJson.GetProperty("ok").GetBoolean());

        foreach (var item in stateJson.GetProperty("items").EnumerateArray())
        {
            string id = item.GetProperty("Id").GetString() ?? "";
            bool installed = item.GetProperty("Installed").GetBoolean();
            if (!installed) continue;

            string ver = item.GetProperty("InstalledVersion").GetString() ?? "";
            if (id.Equals("openrgb", StringComparison.OrdinalIgnoreCase))
            {
                Assert.NotEqual("0.0.0.0", ver);
                Assert.NotEqual("0, 0, 0, 0", ver);
            }
            else if (id.Equals("audio_analyzer", StringComparison.OrdinalIgnoreCase))
            {
                Assert.False(string.IsNullOrWhiteSpace(ver));
            }
        }
    }
}
