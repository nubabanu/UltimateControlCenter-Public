using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class Wave7PortabilityAndSelfHealingTests
{
    [Fact]
    public void PortableTokenExpansionAndContraction_RoundTripsCleanly()
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), $"ucc_w7_tok_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpRoot);
        try
        {
            var prof = new PcProfile
            {
                GameToolsDir = Path.Combine(tmpRoot, "GameTools"),
                SteamRoot = Path.Combine(tmpRoot, "Steam"),
                SaveBackupRoot = "{GameToolsDir}\\SaveBackups",
                SystemStateDir = "{GameToolsDir}\\SystemState"
            };

            string expandedSave = prof.ResolveSaveBackupRoot();
            Assert.Equal(Path.Combine(tmpRoot, "GameTools", "SaveBackups"), expandedSave);

            string expandedState = prof.ResolveSystemStateDir();
            Assert.Equal(Path.Combine(tmpRoot, "GameTools", "SystemState"), expandedState);

            string contracted = UniversalPlatformResolver.TokenizeForPortableMode(
                Path.Combine(tmpRoot, "GameTools", "LocalAI", "llama-vulkan"), prof);
            Assert.Equal(@"{GameToolsDir}\LocalAI\llama-vulkan", contracted);

            string reExpanded = UniversalPlatformResolver.ExpandPortableTokens(contracted, prof);
            Assert.Equal(Path.Combine(tmpRoot, "GameTools", "LocalAI", "llama-vulkan"), reExpanded);
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    [Fact]
    public void DynamicProtectedRootShield_BlocksOsDirs_BareRoots_AndConfiguredVaults_WhileAllowingSubfolders()
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), $"ucc_w7_shield_{Guid.NewGuid():N}");
        string filmVault = Path.Combine(tmpRoot, "MyFilmsVault");
        string subFilm = Path.Combine(filmVault, "Dune.Part.Two.2024");
        string rescueProtected = Path.Combine(tmpRoot, "RescuedData");
        Directory.CreateDirectory(subFilm);
        Directory.CreateDirectory(rescueProtected);
        try
        {
            var prof = new PcProfile
            {
                GameToolsDir = Path.Combine(tmpRoot, "GameTools"),
                FilmRoots = new List<string> { filmVault },
                ProtectedPaths = new List<string> { rescueProtected }
            };

            // Bare drive root & OS Windows folder must always be protected
            string sysRoot = Path.GetPathRoot(Environment.SystemDirectory)!;
            Assert.True(UniversalPlatformResolver.IsProtectedRootPath(sysRoot, out _, prof));
            Assert.True(UniversalPlatformResolver.IsProtectedRootPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out _, prof));

            // Configured vault root itself & ProtectedPaths root must be protected
            Assert.True(UniversalPlatformResolver.IsProtectedRootPath(filmVault, out _, prof));
            Assert.True(UniversalPlatformResolver.IsProtectedRootPath(rescueProtected, out _, prof));

            // A specific movie child folder inside the vault is allowed to be managed/deleted by the user
            Assert.False(UniversalPlatformResolver.IsProtectedRootPath(subFilm, out _, prof));
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    [Fact]
    public void SleepingStorageShield_RespectsManualSleepingPathsAndWakeOverrides()
    {
        var prof = new PcProfile
        {
            DisableArchiveHddWake = true,
            ArchiveFilmRoot = @"X:\ColdMovies",
            ManualSleepingPaths = new List<string> { @"Y:\ColdBackup" },
            ManualWakeAllowedDrives = new List<string>()
        };

        Assert.True(UniversalPlatformResolver.ShouldSkipSleepingStorage(@"X:\ColdMovies\Alien.mkv", prof));
        Assert.True(UniversalPlatformResolver.ShouldSkipSleepingStorage(@"Y:\ColdBackup\Data.zip", prof));

        // Adding X: to ManualWakeAllowedDrives explicitly allows waking X:
        prof.ManualWakeAllowedDrives.Add("X:");
        Assert.False(UniversalPlatformResolver.ShouldSkipSleepingStorage(@"X:\ColdMovies\Alien.mkv", prof));
    }

    [Fact]
    public void NtfsFileIdAnd12KbXxHash64Fingerprint_ProduceDeterministicIdentityAcrossRename()
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), $"ucc_w7_fp_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpRoot);
        try
        {
            string fileA = Path.Combine(tmpRoot, "OriginalGame.exe");
            byte[] payload = new byte[64 * 1024];
            new Random(42).NextBytes(payload);
            File.WriteAllBytes(fileA, payload);

            var (gotIdBefore, vol1, id1) = UniversalPlatformResolver.TryGetNtfsFileId(fileA);
            string hashBefore = UniversalPlatformResolver.ComputeFast12KbFingerprint(fileA);
            Assert.NotEmpty(hashBefore);

            // Rename/move on the same NTFS volume: both 64-bit FileId and 12 KB XxHash64 stay 100% identical!
            string subDir = Path.Combine(tmpRoot, "MovedSubfolder");
            Directory.CreateDirectory(subDir);
            string fileB = Path.Combine(subDir, "OriginalGame.exe");
            File.Move(fileA, fileB);

            var (gotIdAfter, vol2, id2) = UniversalPlatformResolver.TryGetNtfsFileId(fileB);
            string hashAfter = UniversalPlatformResolver.ComputeFast12KbFingerprint(fileB);

            Assert.Equal(hashBefore, hashAfter);
            if (gotIdBefore && gotIdAfter)
            {
                Assert.Equal(vol1, vol2);
                Assert.Equal(id1, id2);
            }
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    [Fact]
    public void Gguf4KbHeaderInspector_ExtractsArchitectureQuantAndReasonableVramEstimate()
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), $"ucc_w7_gguf_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpRoot);
        try
        {
            string fakeGguf = Path.Combine(tmpRoot, "Qwen3.5-9B-Instruct-Q4_K_M.gguf");
            byte[] header = new byte[4096];
            header[0] = (byte)'G'; header[1] = (byte)'G'; header[2] = (byte)'U'; header[3] = (byte)'F';
            byte[] meta = Encoding.ASCII.GetBytes("general.architecture\0qwen3\0");
            Buffer.BlockCopy(meta, 0, header, 32, meta.Length);
            File.WriteAllBytes(fakeGguf, header);

            long simulatedSizeBytes = 5_800_000_000L; // ~5.40 GiB weights
            var (arch, quant, vram4k, vram16k) = Wave7PortabilityAndSelfHealingService.InspectGguf4KbHeaderAndEstimateVram(fakeGguf, simulatedSizeBytes);

            Assert.Equal("QWEN3", arch);
            Assert.Equal("Q4_K_M", quant);
            Assert.InRange(vram4k, 5.9, 7.2);
            Assert.True(vram16k > vram4k);
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    [Fact]
    public void CrossPcEncryptedSync_And_SanitizedFriendBlueprint_NeverLeakSecretsOrOverwriteLocalHardwarePaths()
    {
        string sandboxA = Path.Combine(Path.GetTempPath(), $"ucc_w7_pca_{Guid.NewGuid():N}");
        string sandboxB = Path.Combine(Path.GetTempPath(), $"ucc_w7_pcb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(sandboxA, "ControlCenter"));
        Directory.CreateDirectory(Path.Combine(sandboxB, "ControlCenter"));
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProfPath = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        try
        {
            // Seed PC A with watched TV tracker containing PC A's local folder + personal Wave 6 API key
            File.WriteAllText(
                Path.Combine(sandboxA, "ControlCenter", "tv-series-tracker.json"),
                "[{\"Title\":\"Severance\",\"WatchedEpisodes\":[\"S01E01\",\"S01E02\"],\"LocalFolder\":\"A:\\\\PcASeries\\\\Severance\"}]");
            File.WriteAllText(
                Path.Combine(sandboxA, "ControlCenter", "wave6-open-media.json"),
                "{\"enableInternetArchive\":true,\"itchIoApiKey\":\"sk-supersecretpersonalkey1234567890\"}");

            PcProfileManager.Initialize(sandboxA, sandboxA, Path.Combine(sandboxA, "pc-profile.json"), isolatedMode: true);
            var runnerA = new ProcessRunner();
            using var svcA = new Wave7PortabilityAndSelfHealingService(runnerA);

            // 1. Export Sanitized Friend Blueprint & assert 0 secret leaks
            string blueprint = svcA.ExportSanitizedFriendBlueprintJson();
            Assert.DoesNotContain("sk-supersecretpersonalkey", blueprint, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ucc-friend-blueprint-v1", blueprint);

            // 2. Export AES-256-GCM Encrypted Cross-PC Sync bundle from PC A
            byte[] encrypted = svcA.BuildEncryptedCrossPcIdentityBundle("correct-horse-battery-staple", includeRecentSaveZips: false);
            Assert.True(encrypted.Length > 64);
            Assert.Equal("UCC7SYNC", Encoding.ASCII.GetString(encrypted, 0, 8));

            // 3. Switch to PC B (which has its OWN local folder for Severance!) and import bundle
            File.WriteAllText(
                Path.Combine(sandboxB, "ControlCenter", "tv-series-tracker.json"),
                "[{\"Title\":\"Severance\",\"WatchedEpisodes\":[\"S01E01\"],\"LocalFolder\":\"B:\\\\PcBOwnDrive\\\\Severance\"}]");

            PcProfileManager.Initialize(sandboxB, sandboxB, Path.Combine(sandboxB, "pc-profile.json"), isolatedMode: true);
            string pcBOriginalVault = PcProfileManager.Current.PrimaryGameVault;
            var runnerB = new ProcessRunner();
            using var svcB = new Wave7PortabilityAndSelfHealingService(runnerB);

            var importRes = JsonSerializer.SerializeToNode(svcB.ImportEncryptedCrossPcIdentityBundle(encrypted, "correct-horse-battery-staple"))!.AsObject();
            Assert.True(importRes["ok"]!.GetValue<bool>());

            // Verify watched episode progress synced from PC A while PC B's own LocalFolder & PcProfile stayed 100% intact!
            var mergedTv = JsonNode.Parse(File.ReadAllText(Path.Combine(sandboxB, "ControlCenter", "tv-series-tracker.json")))!.AsArray();
            Assert.Equal(2, mergedTv[0]!["WatchedEpisodes"]!.AsArray().Count);
            Assert.Equal(@"B:\PcBOwnDrive\Severance", mergedTv[0]!["LocalFolder"]!.GetValue<string>());
            Assert.Equal(pcBOriginalVault, PcProfileManager.Current.PrimaryGameVault);

            // 4. Verify Ludusavi config.yaml auto-generation in isolated portable mode writes to portable state dir
            var luduRes = JsonSerializer.SerializeToNode(svcB.SyncLudusaviConfigFromProfile(emitToast: false))!.AsObject();
            Assert.True(luduRes["ok"]!.GetValue<bool>());
            string yamlPath = luduRes["configYamlPath"]!.GetValue<string>();
            Assert.StartsWith(sandboxB, yamlPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(yamlPath));
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProfPath) ? null : prevProfPath, prevIso);
            try { Directory.Delete(sandboxA, true); } catch { }
            try { Directory.Delete(sandboxB, true); } catch { }
        }
    }
}
