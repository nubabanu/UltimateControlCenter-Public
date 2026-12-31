using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class DotNet11AndOnnxUnlockTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ControlCenter repo root.");
    }

    [Fact]
    public async Task FastCompressionHelper_ZstdRoundTrip_GZipBackwardCompat_AndAtomicDiskIo()
    {
        string sample = string.Concat(Enumerable.Repeat(
            "UltimateControlCenter v10.34.0 Zstandard + .NET 11 + Türkçe ğüşiöç + Deutsch äöüß\n", 120));

        byte[] zstd = FastCompressionHelper.CompressUtf8(sample, level: 3);
        Assert.True(FastCompressionHelper.IsZstdPayload(zstd));
        Assert.True(zstd.Length < Encoding.UTF8.GetByteCount(sample) / 10);
        Assert.Equal(sample, FastCompressionHelper.DecompressToUtf8(zstd));

        // Legacy GZip payload must decompress transparently via DecompressAuto
        byte[] gzBytes;
        using (var ms = new MemoryStream())
        {
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
            {
                byte[] raw = Encoding.UTF8.GetBytes(sample);
                gz.Write(raw, 0, raw.Length);
            }
            gzBytes = ms.ToArray();
        }
        Assert.True(FastCompressionHelper.IsGZipPayload(gzBytes));
        Assert.Equal(sample, FastCompressionHelper.DecompressToUtf8(gzBytes));

        // Uncompressed UTF-8 pass-through
        byte[] plainBytes = Encoding.UTF8.GetBytes(sample);
        Assert.Equal(sample, FastCompressionHelper.DecompressToUtf8(plainBytes));

        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_zstd_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string filePath = Path.Combine(tempDir, "cache.json.zst");
            await FastCompressionHelper.WriteCompressedUtf8Async(filePath, sample);
            Assert.True(File.Exists(filePath));
            Assert.True(FastCompressionHelper.IsZstdPayload(await File.ReadAllBytesAsync(filePath)));
            string restored = await FastCompressionHelper.ReadDecompressedUtf8Async(filePath);
            Assert.Equal(sample, restored);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SqliteCatalogFtsCache_WalFts5PrefixSearch_DiacriticFolding_AndFingerprintFastPath()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_fts5_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "catalog-fts-test.sqlite");

        try
        {
            using (var svc = new SqliteCatalogFtsCacheService(dbPath))
            {
                var rows = new (string Id, string Title, string Meta)[]
                {
                    ("g1", "Baldur's Gate 3", "CRPG Co-Op Turn-Based Larian Fantasy"),
                    ("g2", "Kingdom Come: Deliverance II", "Medieval Bohemia RPG Warhorse"),
                    ("f1", "Düğün Dernek", "Türk Komedi Filmi Sivas"),
                    ("f2", "München Noir", "Deutsch Krimi Spannung 2026")
                };

                Assert.True(svc.UpsertDomainCatalog("mixed", "fp-v1", rows));
                // Identical fingerprint must short-circuit without re-writing
                Assert.False(svc.UpsertDomainCatalog("mixed", "fp-v1", rows));

                // Hostile FTS5 punctuation / boolean operator input must never throw and must match Baldur's Gate 3
                var bgHits = svc.SearchIds("mixed", "\"Baldur's\": AND (Gate) - 3*");
                Assert.Contains("g1", bgHits);

                // Unicode61 diacritic folding: ASCII "dugun" -> "Düğün", "munchen" -> "München"
                var trHits = svc.SearchIds("mixed", "dugun komed");
                Assert.Contains("f1", trHits);

                var deHits = svc.SearchIds("mixed", "munchen krim");
                Assert.Contains("f2", deHits);

                // Updated fingerprint must trigger a fresh upsert
                Assert.True(svc.UpsertDomainCatalog("mixed", "fp-v2", rows.Take(2)));
                Assert.Empty(svc.SearchIds("mixed", "munchen"));
            }

            // Pooling=false ensures deterministic file-handle release immediately after Dispose()
            File.Delete(dbPath);
            Assert.False(File.Exists(dbPath));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SimdSearchValues_AndTensorPrimitives_ProduceExactResults()
    {
        var sv = SqliteCatalogFtsCacheService.CreateKeywordSearchValues(
            new[] { "split-screen", "local co-op", "couch", "eşli oyun" });

        Assert.True(SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd("Awesome Couch Adventure 4K", sv));
        Assert.True(SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd("Harika Eşli Oyun Deneyimi", sv));
        Assert.False(SqliteCatalogFtsCacheService.ContainsAnyKeywordSimd("Singleplayer Competitive Tactical", sv));

        Assert.True(SqliteCatalogFtsCacheService.MatchesAllTokensFast(
            "Black Myth: Wukong Action RPG", new[] { "black", "wukong", "rpg" }));
        Assert.False(SqliteCatalogFtsCacheService.MatchesAllTokensFast(
            "Black Myth: Wukong Action RPG", new[] { "black", "racing" }));

        // 384-dim vector matching multilingual-e5-small embedding width (exercises AVX-512 / AVX2 lanes + scalar tail)
        var a = new float[384];
        var b = new float[384];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = MathF.Sin((i + 1) * 0.13f);
            b[i] = -a[i];
        }

        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(a);
        Wave4SemanticMediaAndHardwareService.L2NormalizeInPlace(b);

        float selfCos = Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(a, a);
        float oppCos = Wave4SemanticMediaAndHardwareService.CosineDotProductSimd(a, b);
        Assert.InRange(selfCos, 0.9999f, 1.0001f);
        Assert.InRange(oppCos, -1.0001f, -0.9999f);
    }

    [Fact]
    public async Task NativeOnnxVocalSeparator_MixedRadix6144StftIstft_ReconstructsStereoAudioAccurately()
    {
        const int sampleCount = 32_768;
        var left = new float[sampleCount];
        var right = new float[sampleCount];

        for (int i = 0; i < sampleCount; i++)
        {
            float t = i / 44100f;
            left[i] = 0.45f * MathF.Sin(2f * MathF.PI * 110f * t)
                    + 0.30f * MathF.Sin(2f * MathF.PI * 440f * t)
                    + 0.15f * MathF.Cos(2f * MathF.PI * 2637f * t);
            right[i] = 0.40f * MathF.Cos(2f * MathF.PI * 220f * t)
                     + 0.25f * MathF.Sin(2f * MathF.PI * 1760f * t)
                     + 0.20f * MathF.Sin(2f * MathF.PI * 7040f * t);
        }

        var (recL, recR) = NativeOnnxVocalSeparator.StftIstftRoundTripForTest(
            left, right, nFft: NativeOnnxVocalSeparator.DefaultNFft, hop: NativeOnnxVocalSeparator.DefaultHopLength);

        Assert.Equal(sampleCount, recL.Length);
        Assert.Equal(sampleCount, recR.Length);

        float maxErr = 0f;
        for (int i = 1024; i < sampleCount - 1024; i++)
        {
            maxErr = MathF.Max(maxErr, MathF.Abs(left[i] - recL[i]));
            maxErr = MathF.Max(maxErr, MathF.Abs(right[i] - recR[i]));
        }
        Assert.True(maxErr < 1e-4f, $"Expected mixed-radix nFft=6144 STFT/ISTFT reconstruction error < 1e-4f, got {maxErr}.");

        // Graceful offline non-throwing fallback check
        bool missingResult = await NativeOnnxVocalSeparator.TrySeparateInstrumentalAsync(
            Path.Combine(Path.GetTempPath(), "nonexistent_" + Guid.NewGuid().ToString("N") + ".mp3"),
            Path.Combine(Path.GetTempPath(), "out_" + Guid.NewGuid().ToString("N") + ".mp3"),
            allowAutoDownload: false);
        Assert.False(missingResult);
    }

    [Fact]
    public void DotNet11_AndVite8Rolldown_CodebaseInvariants_AreEnforcedEndToEnd()
    {
        string root = FindRepoRoot();
        var serviceFiles = Directory.EnumerateFiles(Path.Combine(root, "src", "Services"), "*.cs", SearchOption.AllDirectories).ToList();

        int lockFieldCount = serviceFiles.Sum(f => Regex.Matches(File.ReadAllText(f), @"\breadonly\s+Lock\s+").Count);
        Assert.True(lockFieldCount >= 90, $"Expected >=90 System.Threading.Lock fields across src/Services, found {lockFieldCount}.");

        int generatedRegexCount = serviceFiles.Sum(f => Regex.Matches(File.ReadAllText(f), @"\[GeneratedRegex\(").Count);
        Assert.True(generatedRegexCount >= 110, $"Expected >=110 [GeneratedRegex] compile-time DFA methods across src/Services, found {generatedRegexCount}.");

        string wave3 = File.ReadAllText(Path.Combine(root, "src", "Services", "Wave3PartyPacksAndStreamingService.cs"));
        Assert.Contains("ZipArchive.CreateAsync(", wave3);

        string wave4 = File.ReadAllText(Path.Combine(root, "src", "Services", "Wave4SemanticMediaAndHardwareService.cs"));
        Assert.Contains("EmbedBatchOnnx(", wave4);
        Assert.Contains("TensorPrimitives.Dot(", wave4);
        Assert.Contains("ZstandardStream", wave4);
        Assert.DoesNotContain("ZstdSharp", wave4);

        string wave5 = File.ReadAllText(Path.Combine(root, "src", "Services", "Wave5CloudPerksAndEcosystemService.cs"));
        Assert.Contains("NativeOnnxVocalSeparator.TrySeparateInstrumentalAsync(", wave5);

        string viteCfg = File.ReadAllText(Path.Combine(root, "ui-src", "vite.config.js"));
        Assert.Contains("rolldownOptions", viteCfg);
        Assert.Contains("codeSplitting", viteCfg);

        string echartBox = File.ReadAllText(Path.Combine(root, "ui-src", "src", "components", "EChartBox.vue"));
        Assert.Contains("from 'echarts/core'", echartBox);
        Assert.DoesNotContain("from 'echarts'", echartBox);

        string friendsParty = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "FriendsPartyView.vue"));
        Assert.Contains("import('livekit-client')", friendsParty);
        Assert.DoesNotContain("from 'livekit-client'", friendsParty);

        string useI18n = File.ReadAllText(Path.Combine(root, "ui-src", "src", "composables", "useI18n.js"));
        Assert.Contains("import('../locales/i18nCatalogTr')", useI18n);
        Assert.Contains("import('../locales/i18nCatalogDe')", useI18n);
    }
}
