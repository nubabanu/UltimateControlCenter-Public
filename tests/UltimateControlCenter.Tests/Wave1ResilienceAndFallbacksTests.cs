using System.Net;
using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class Wave1ResilienceAndFallbacksTests
{
    [Fact]
    public void AtomicJsonStore_RotatesPrevBackup_AndAutoRecoversFromZeroByteOrNullFilledPowerLossCorruption()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_atomic_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string dbPath = Path.Combine(tempDir, "games-meta-db.json");

            // 1. Initial write
            AtomicJsonStore.WriteText(dbPath, """{"game1":{"scorePct":95}}""", writeShaSidecar: true);
            Assert.True(File.Exists(dbPath));
            Assert.True(File.Exists(dbPath + ".sha256"));

            // 2. Second write -> must rotate first payload into .prev
            AtomicJsonStore.WriteText(dbPath, """{"game1":{"scorePct":95},"game2":{"scorePct":98}}""", writeShaSidecar: true);
            Assert.True(File.Exists(dbPath + ".prev"));
            Assert.Contains("game1", File.ReadAllText(dbPath + ".prev"));

            // 3. Simulate sudden PC power cut filling primary file with 256 KB of 0x00 null bytes!
            File.WriteAllBytes(dbPath, new byte[262144]);
            Assert.True(AtomicJsonStore.IsCorruptJsonContent(File.ReadAllText(dbPath)));

            // 4. ReadTextOrRecoverPrev must transparently restore from .prev!
            string? recovered = AtomicJsonStore.ReadTextOrRecoverPrev(dbPath);
            Assert.NotNull(recovered);
            Assert.Contains("game1", recovered!);
            Assert.False(AtomicJsonStore.IsCorruptJsonContent(File.ReadAllText(dbPath)));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task AtomicJsonStore_ConcurrentParallelWriters_NeverCollideOrCorruptJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_atomic_race_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string histPath = Path.Combine(tempDir, "live-events-history.json");
            var tasks = Enumerable.Range(0, 24).Select(i => Task.Run(() =>
            {
                var payload = new { writer = i, ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), items = new[] { "a", "b", "c" } };
                AtomicJsonStore.WriteJson(histPath, payload);
            })).ToArray();

            await Task.WhenAll(tasks);

            string? finalJson = AtomicJsonStore.ReadTextOrRecoverPrev(histPath);
            Assert.False(string.IsNullOrWhiteSpace(finalJson));
            using var doc = JsonDocument.Parse(finalJson!);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
            // Zero leftover .tmp files
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AtomicJsonStore_InspectAndHealDirectory_NeverQuarantinesActivelyLockedFile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_inspect_lock_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string activeFile = Path.Combine(tempDir, "active-config.json");
            File.WriteAllText(activeFile, """{"ok":true}""", new UTF8Encoding(false));

            // Hold an exclusive FileShare.None lock simulating an external tool mid-write
            using (var exclusiveLock = new FileStream(activeFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var res = AtomicJsonStore.InspectAndHealDirectory(tempDir, autoHeal: true);
                Assert.Equal(1, res.HealthyCount);
                Assert.Empty(res.QuarantinedCorrupt);
            }

            Assert.True(File.Exists(activeFile));
            Assert.Empty(Directory.GetFiles(tempDir, "*.corrupt_*.bak"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DohResilientNetwork_FiltersSinkholeAndPrivateIps_AndParsesCloudflareDnsJson()
    {
        Assert.True(DohResilientNetwork.IsSinkholeOrPrivateIp(IPAddress.Parse("0.0.0.0")));
        Assert.True(DohResilientNetwork.IsSinkholeOrPrivateIp(IPAddress.Parse("127.0.0.1")));
        Assert.True(DohResilientNetwork.IsSinkholeOrPrivateIp(IPAddress.Parse("192.168.1.1")));
        Assert.True(DohResilientNetwork.IsSinkholeOrPrivateIp(IPAddress.Parse("167.233.14.14"))); // CUII notice sinkhole
        Assert.False(DohResilientNetwork.IsSinkholeOrPrivateIp(IPAddress.Parse("104.21.18.44")));

        const string sampleDohJson = """
        {
          "Status": 0,
          "Answer": [
            { "name": "yts.mx", "type": 5, "TTL": 300, "data": "yts.mx.cdn.cloudflare.net." },
            { "name": "yts.mx", "type": 1, "TTL": 240, "data": "0.0.0.0" },
            { "name": "yts.mx", "type": 1, "TTL": 240, "data": "104.21.18.44" },
            { "name": "yts.mx", "type": 1, "TTL": 180, "data": "172.67.181.99" }
          ]
        }
        """;

        var ips = DohResilientNetwork.ParseDnsJsonAnswers(sampleDohJson, out int ttl);
        Assert.Equal(2, ips.Length);
        Assert.Contains(IPAddress.Parse("104.21.18.44"), ips);
        Assert.Contains(IPAddress.Parse("172.67.181.99"), ips);
        Assert.Equal(180, ttl);
    }

    [Fact]
    public void ModernHosterResolver_GofileDynamicToken_AndMultiPartArchiveVerifier_WorkDeterministically()
    {
        string t1 = ModernHosterResolver.ComputeGofileDynamicWebsiteToken("UA", "en-US", "tok123", 1735300000L, "gf2026");
        string t2 = ModernHosterResolver.ComputeGofileDynamicWebsiteToken("UA", "en-US", "tok123", 1735300100L, "gf2026");
        Assert.Equal(64, t1.Length);
        Assert.Equal(t1, t2); // within same 4h bucket

        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_multipart_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string p1 = Path.Combine(tempDir, "CoolGame.part01.rar");
            string p3 = Path.Combine(tempDir, "CoolGame.part03.rar");
            File.WriteAllText(p1, "part1");
            File.WriteAllText(p3, "part3");

            // Missing part02.rar must be flagged!
            var incomplete = HydraParityService.VerifyMultiPartArchiveCompleteness(p1);
            Assert.False(incomplete.AllPresent);
            Assert.Contains("CoolGame.part02.rar", incomplete.MissingNote);

            // Adding part02.rar while part04.rar.uccpart is still downloading must wait!
            File.WriteAllText(Path.Combine(tempDir, "CoolGame.part02.rar"), "part2");
            string activeUccPart = Path.Combine(tempDir, "CoolGame.part04.rar.uccpart");
            File.WriteAllText(activeUccPart, "downloading");
            var stillDownloading = HydraParityService.VerifyMultiPartArchiveCompleteness(p1);
            Assert.False(stillDownloading.AllPresent);

            File.Delete(activeUccPart);
            var complete = HydraParityService.VerifyMultiPartArchiveCompleteness(p1);
            Assert.True(complete.AllPresent);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void BluetoothStereoMicGuard_DetectsHandsFreeMonoProfileWithoutFlaggingA2dpStereo()
    {
        Assert.True(UniversalAutoOptimizerService.IsBluetoothHandsFreeMonoEndpoint("Headset (WH-1000XM5 Hands-Free AG Audio)"));
        Assert.True(UniversalAutoOptimizerService.IsBluetoothHandsFreeMonoEndpoint("AirPods Pro - HandsFree"));
        Assert.False(UniversalAutoOptimizerService.IsBluetoothHandsFreeMonoEndpoint("Headphones (WH-1000XM5 Stereo)"));
        Assert.False(UniversalAutoOptimizerService.IsBluetoothHandsFreeMonoEndpoint("MMX 330 PRO (Realtek(R) Audio)"));
    }
}
