using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class AllInOneFriendExeAndFullTrilingualTests
{
    private static string ResolveRepoRoot()
    {
        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        while (cur != null)
        {
            if (File.Exists(Path.Combine(cur.FullName, "UltimateControlCenter.sln"))
                || Directory.Exists(Path.Combine(cur.FullName, "ui-src")))
            {
                return cur.FullName;
            }
            cur = cur.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate UltimateControlCenter repository root from test base directory.");
    }

    [Fact]
    public async Task BuildAllInOneFriendExe_CompilesRealExe_ExtractsPayload_AndAutoAppliesFirstBootFriendOnboarding()
    {
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;

        string hostGtDir = Path.Combine(Path.GetTempPath(), $"ucc_sfe_host_{Guid.NewGuid():N}");
        string extractDir = Path.Combine(Path.GetTempPath(), $"ucc_sfe_extract_{Guid.NewGuid():N}");
        string friendGtDir = Path.Combine(Path.GetTempPath(), $"ucc_sfe_friend_{Guid.NewGuid():N}");

        try
        {
            // 1. Setup synthetic host app directory (including a personal config file to prove personal state is stripped)
            string hostAppDir = Path.Combine(hostGtDir, "ControlCenter", "app");
            Directory.CreateDirectory(Path.Combine(hostAppDir, "wwwroot"));
            Directory.CreateDirectory(Path.Combine(hostAppDir, "Data"));
            await File.WriteAllBytesAsync(Path.Combine(hostAppDir, "UltimateControlCenter.exe"), Encoding.ASCII.GetBytes("MZ-SYNTHETIC-UCC-PORTABLE-BINARY"));
            await File.WriteAllTextAsync(Path.Combine(hostAppDir, "wwwroot", "index.html"), "<!doctype html><title>UCC</title>");
            await File.WriteAllTextAsync(Path.Combine(hostAppDir, "Data", "catalog.json"), "{\"ok\":true}");
            await File.WriteAllTextAsync(Path.Combine(hostAppDir, "user-customization.json"), "{\"secret\":\"MUST_NEVER_SHIP\"}");

            PcProfileManager.Initialize(hostGtDir, hostGtDir, Path.Combine(hostGtDir, "pc-profile.json"), isolatedMode: true);
            var hostRunner = new ProcessRunner();
            var hostCloud = new CloudPartyAndSyncService(hostRunner);
            var hostPcgw = new OptimizedGuideImportAndPcgwService(hostRunner);
            var hostWave4 = new Wave4SemanticMediaAndHardwareService(hostRunner);
            var hostWave5 = new Wave5CloudPerksAndEcosystemService(hostRunner, hostCloud, hostPcgw, hostWave4);
            var hostCustom = new UserCustomizationAndRulesService(hostRunner) { PortableAppDirectory = hostAppDir };
            hostCustom.AttachCloudAndWave5Services(hostCloud, hostWave5);

            // Add a custom link on host so we can verify the sanitized Friend Pack transfers cleanly to Player
            using (var linkDoc = JsonDocument.Parse("""
            {
                "customLinks": [
                    {
                        "id": "lnk_player_coop",
                        "label": "Co-Op Night Picks",
                        "hue": "emerald",
                        "scope": "game",
                        "urlTemplate": "https://store.steampowered.com/search/?term={q}",
                        "enabled": true
                    }
                ]
            }
            """))
            {
                hostCustom.SaveLinksIndexersAndCompanions(linkDoc.RootElement);
            }

            // 2. Compile real single-file Windows x64 Friend .EXE for Player with Turkish UI default, Friend Pack & scoped room token
            var buildRes = await hostCustom.BuildAllInOneFriendExeAsync(
                friendName: "Player",
                preferredUiLang: "tr",
                includeFriendPack: true,
                mintScopedToken: true);

            using var resDoc = JsonDocument.Parse(JsonSerializer.Serialize(buildRes));
            var root = resDoc.RootElement;
            Assert.True(root.GetProperty("ok").GetBoolean(), root.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : "BuildAllInOneFriendExeAsync failed");

            string exePath = root.GetProperty("exePath").GetString() ?? "";
            string fileName = root.GetProperty("fileName").GetString() ?? "";
            string sha256 = root.GetProperty("sha256").GetString() ?? "";
            string mintedTokenId = root.GetProperty("tokenId").GetString() ?? "";

            Assert.EndsWith("-For-Player.exe", fileName, StringComparison.Ordinal);
            Assert.True(File.Exists(exePath), $"Expected compiled Friend EXE at '{exePath}'");
            Assert.Equal(64, sha256.Length);
            Assert.True(root.GetProperty("scopedTokenMinted").GetBoolean());
            Assert.True(root.GetProperty("friendPackEmbedded").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(mintedTokenId));

            // 3. Execute the compiled single-file Friend .EXE in --silent mode to extract payload natively
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = $"--silent --dir \"{extractDir}\" --no-launch --no-shortcuts",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            using (var proc = Process.Start(psi))
            {
                Assert.NotNull(proc);
                bool exited = proc!.WaitForExit(30_000);
                Assert.True(exited, "Friend self-extractor .EXE timed out during --silent extraction");
                string stderr = await proc.StandardError.ReadToEndAsync();
                Assert.True(proc.ExitCode == 0, $"Self-extractor exited with {proc.ExitCode}: {stderr}");
            }

            string extractedAppExe = Path.Combine(extractDir, "UltimateControlCenter.exe");
            string extractedBundleJson = Path.Combine(extractDir, "bundled-friend-onboarding.json");
            Assert.True(File.Exists(extractedAppExe), "Extracted UltimateControlCenter.exe missing");
            Assert.True(File.Exists(Path.Combine(extractDir, "wwwroot", "index.html")), "Extracted wwwroot/index.html missing");
            Assert.True(File.Exists(extractedBundleJson), "Extracted bundled-friend-onboarding.json missing");
            Assert.False(File.Exists(Path.Combine(extractDir, "user-customization.json")), "Personal user-customization.json must never be packaged!");


            string rawOnboardingText = await File.ReadAllTextAsync(extractedBundleJson);
            Assert.DoesNotContain("MUST_NEVER_SHIP", rawOnboardingText, StringComparison.Ordinal);

            // 4. Simulate Player's first boot on a brand-new PC profile and verify automatic onboarding + idempotency
            Directory.CreateDirectory(Path.Combine(friendGtDir, "ControlCenter"));
            PcProfileManager.Initialize(friendGtDir, friendGtDir, Path.Combine(friendGtDir, "pc-profile.json"), isolatedMode: true);

            var friendRunner = new ProcessRunner();
            var friendCloud = new CloudPartyAndSyncService(friendRunner);
            var friendPcgw = new OptimizedGuideImportAndPcgwService(friendRunner);
            var friendWave4 = new Wave4SemanticMediaAndHardwareService(friendRunner);
            var friendWave5 = new Wave5CloudPerksAndEcosystemService(friendRunner, friendCloud, friendPcgw, friendWave4);
            var friendCustom = new UserCustomizationAndRulesService(friendRunner);
            friendCustom.AttachCloudAndWave5Services(friendCloud, friendWave5);

            bool appliedFirst = await friendCustom.ApplyBundledFriendOnboardingIfPresentAsync(extractDir);
            Assert.True(appliedFirst, "Expected first-boot friend onboarding to apply");
            Assert.False(File.Exists(extractedBundleJson), "bundled-friend-onboarding.json should be deleted after first-boot import");

            string markerPath = Path.Combine(friendGtDir, "ControlCenter", "friend-onboarding-applied.json");
            Assert.True(File.Exists(markerPath), "friend-onboarding-applied.json marker must be written");

            var snap = friendCustom.GetRawStateSnapshot(applyHotConfigDisabledScrapers: false);
            Assert.Equal("Player", snap.Profile.PrimaryUserName);
            Assert.Equal("tr", snap.Profile.DefaultUiLang);
            Assert.Contains(snap.CustomLinks, l => l.Id == "lnk_player_coop" && l.Label == "Co-Op Night Picks");

            var friendCloudCfg = friendCloud.GetRawConfig();
            Assert.True(friendCloudCfg.CloudRelayEnabled);
            Assert.True(friendCloudCfg.AutoConnectOnBoot);
            Assert.False(string.IsNullOrWhiteSpace(friendCloudCfg.RoomToken));

            // Marker file must never leak the raw secret token string
            string markerText = await File.ReadAllTextAsync(markerPath);
            Assert.DoesNotContain(friendCloudCfg.RoomToken, markerText, StringComparison.Ordinal);

            // Second invocation must be a strict no-op
            bool appliedSecond = await friendCustom.ApplyBundledFriendOnboardingIfPresentAsync(extractDir);
            Assert.False(appliedSecond);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                try { PcProfileManager.Initialize(prevGt, prevWs, string.IsNullOrWhiteSpace(prevProf) ? null : prevProf, prevIso); } catch { }
            foreach (var d in new[] { hostGtDir, extractDir, friendGtDir })
            {
                try { if (Directory.Exists(d)) Directory.Delete(d, recursive: true); } catch { }
            }
        }
    }

    [Fact]
    public void FullTrilingualCatalogs_Contain6500PlusVerifiedEntriesEach_ZeroDrivePaths_AndFullComponentWiring()
    {
        string repoRoot = ResolveRepoRoot();
        string trPath = Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogTr.js");
        string dePath = Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogDe.js");

        Assert.True(File.Exists(trPath), "Missing i18nCatalogTr.js");
        Assert.True(File.Exists(dePath), "Missing i18nCatalogDe.js");

        string trSrc = File.ReadAllText(trPath);
        string deSrc = File.ReadAllText(dePath);

        int trKeyCount = Regex.Matches(trSrc, "^  \"", RegexOptions.Multiline).Count;
        int deKeyCount = Regex.Matches(deSrc, "^  \"", RegexOptions.Multiline).Count;

        Assert.True(trKeyCount >= 6500, $"Expected >= 6500 Turkish catalog entries, found {trKeyCount}");
        Assert.True(deKeyCount >= 6500, $"Expected >= 6500 German catalog entries, found {deKeyCount}");

        var drivePathRx = new Regex(@"\b[A-Za-z]:[\\/]");
        Assert.DoesNotMatch(drivePathRx, trSrc);
        Assert.DoesNotMatch(drivePathRx, deSrc);

        // Verify new All-in-One Friend .EXE strings are localized in both TR and DE
        Assert.Contains("Hepsi Bir Arada Tek Dosyalı Arkadaş .EXE Oluştur", trSrc, StringComparison.Ordinal);
        Assert.Contains("Komplette Einzeldatei-Freundes-.EXE erstellen", deSrc, StringComparison.Ordinal);

        // Verify GlobalHoverTooltip, ConfirmDialog, CardContextMenu, and appStore toast notifications all wire i18n translation
        string hoverTooltip = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "components", "GlobalHoverTooltip.vue"));
        string useConfirm = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "composables", "useConfirm.js"));
        string contextMenu = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "components", "CardContextMenu.vue"));
        string appStore = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "stores", "appStore.js"));

        Assert.Contains("getOriginalNodeEnglishText", hoverTooltip, StringComparison.Ordinal);
        Assert.Contains("translatePhrase", hoverTooltip, StringComparison.Ordinal);
        Assert.Contains("translatePhrase", useConfirm, StringComparison.Ordinal);
        Assert.Contains("translatePhrase", contextMenu, StringComparison.Ordinal);
        Assert.Contains("translatePhrase", appStore, StringComparison.Ordinal);
        Assert.Contains("defaultUiLang", appStore, StringComparison.Ordinal);
    }
}
