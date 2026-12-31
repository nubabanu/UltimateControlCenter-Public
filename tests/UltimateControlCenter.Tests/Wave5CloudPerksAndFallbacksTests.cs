using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class Wave5CloudPerksAndFallbacksTests
{
    private static string CreateIsolatedGameToolsDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"ucc_wave5_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "ControlCenter"));
        PcProfileManager.Initialize(dir, dir, "TEST-RIG", true);
        return dir;
    }

    [Fact]
    public async Task AiHybridRouter_Includes12ConfigurableProvidersAndPrioritizesZeroVramWhileGaming_WithLocalFallback()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var router = new AiHybridRouterAndVisionService(runner);
            var defaults = AiHybridRouterConfig.CreateDefaultProviders();
            Assert.True(defaults.Count >= 12);
            foreach (var id in new[] { "ucc_cloud_turbo", "cerebras", "groq", "sambanova", "mistral", "fireworks", "cohere", "openrouter", "gemini", "nebius", "xai", "custom_openai" })
            {
                Assert.Contains(defaults, p => p.Id == id);
            }

            bool isGaming = true;
            router.AttachCloudPartyAndGameContext(
                () => ("https://ucc.zuhal.dev", "rm_test01", "room_secret_token_12345"),
                () => isGaming);

            using var cfgDoc = JsonDocument.Parse("""
            {
                "routingMode": "auto_hybrid",
                "cloudRoutingEnabled": true,
                "autoFallbackToLocal": true,
                "autoZeroVramWhileGaming": true,
                "lemonadeEnabled": false
            }
            """);
            router.UpdateConfig(cfgDoc.RootElement);

            // While gaming: 0-VRAM Cloud Turbo target comes FIRST, followed automatically by Local llama.cpp fallback!
            var gamingRoutes = await router.ResolveOrderedTargetsAsync("chat", 18080, hasLocalLlamaReady: true);
            Assert.True(gamingRoutes.Count >= 2);
            Assert.Equal("ucc_cloud_turbo", gamingRoutes[0].ProviderId);
            Assert.Equal("https://ucc.zuhal.dev/api/room/rm_test01/turbo/chat/completions", gamingRoutes[0].ChatEndpointUrl);
            Assert.Equal("local_llama", gamingRoutes[^1].ProviderId);

            // When not gaming (or if AutoZeroVramWhileGaming is toggled OFF): Local llama.cpp comes first in auto_hybrid!
            isGaming = false;
            var desktopRoutes = await router.ResolveOrderedTargetsAsync("chat", 18080, hasLocalLlamaReady: true);
            Assert.Equal("local_llama", desktopRoutes[0].ProviderId);
            Assert.Contains(desktopRoutes, r => r.ProviderId == "ucc_cloud_turbo");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task Wave5_LocalOnlyModesAndOfflineFallbacks_NeverRequireCloudKeys()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            using var cfgDoc = JsonDocument.Parse("""
            {
                "neuralTtsMode": "local_only",
                "cloudSttMode": "local_only",
                "webExtractMode": "local_only",
                "watchPartyTopologyMode": "lan_offline_only",
                "cloudGpuMode": "local_cpu_only",
                "hotConfigMode": "local_only"
            }
            """);
            var st = JsonSerializer.SerializeToElement(wave5.UpdateConfig(cfgDoc.RootElement));
            Assert.True(st.GetProperty("ok").GetBoolean());
            Assert.Equal("local_only", st.GetProperty("config").GetProperty("neuralTtsMode").GetString());

            // TTS returns clean null/local_only immediately so caller plays local offline SAPI5 without stalling
            var tts = await wave5.TrySynthesizeCloudNeuralTtsMp3Async("Hello offline world", "en");
            Assert.Null(tts.Mp3Bytes);
            Assert.Equal("local_only", tts.ProviderUsed);

            // Watch party resolves 100% offline LAN topology cleanly
            var topo = JsonSerializer.SerializeToElement(await wave5.ResolveOptimalWatchPartySessionAsync(5, "Host"));
            Assert.True(topo.GetProperty("ok").GetBoolean());
            Assert.Equal("lan_offline_p2p", topo.GetProperty("selectedTopology").GetString());
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task Wave5_LiveKitJwtAndTopologySelector_SwitchesCleanlyAndFallsBackToSwarmOrTurn()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            // Verify standard 3-part HS256 JWT generation for LiveKit Cloud SFU
            string jwt = Wave5CloudPerksAndEcosystemService.MintLocalLiveKitJwt("APITestKey", "example-key", "ucc_room1", "peer_1", "Host");
            string[] parts = jwt.Split('.');
            Assert.Equal(3, parts.Length);

            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            // With local LiveKit credentials configured, 4 peers selects livekit_cloud_sfu, while 2 peers uses low-latency P2P/TURN
            using var lkDoc = JsonDocument.Parse("""
            {
                "watchPartyTopologyMode": "auto_smart",
                "sfuAutoPeerThreshold": 3,
                "useEdgeMintedLiveKitTokens": false,
                "liveKitUrl": "wss://demo.livekit.cloud",
                "liveKitApiKey": "APIDemoKey",
                "liveKitApiSecret": "Demoexample-key"
            }
            """);
            wave5.UpdateConfig(lkDoc.RootElement);

            var fourPeers = JsonSerializer.SerializeToElement(await wave5.ResolveOptimalWatchPartySessionAsync(4, "Host"));
            Assert.True(fourPeers.GetProperty("sfuUsed").GetBoolean());
            Assert.Equal("livekit_cloud_sfu", fourPeers.GetProperty("selectedTopology").GetString());

            var twoPeers = JsonSerializer.SerializeToElement(await wave5.ResolveOptimalWatchPartySessionAsync(2, "Host"));
            Assert.False(twoPeers.GetProperty("sfuUsed").GetBoolean());
            Assert.Equal("p2p_cloudflare_turn_tls443", twoPeers.GetProperty("selectedTopology").GetString());
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task Wave5_ScopedFriendTokens_MintVerifyAndRevokeCleanlyViaLocalHmacFallback()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            var created = JsonSerializer.SerializeToElement(await wave5.CreateScopedFriendTokenAsync("Guest", 24));
            Assert.True(created.GetProperty("ok").GetBoolean());
            Assert.Equal("local_hmac", created.GetProperty("provider").GetString());
            string rawTok = created.GetProperty("friendToken").GetString()!;
            string tokId = created.GetProperty("tokenId").GetString()!;

            Assert.True(wave5.VerifyLocalSignedFriendToken(rawTok, out string reason1));
            Assert.Equal("valid", reason1);

            // Tampered signature must be rejected
            Assert.False(wave5.VerifyLocalSignedFriendToken(rawTok[..^2] + "ff", out _));

            // Revoked token must be rejected immediately
            await wave5.RevokeScopedFriendTokenAsync(tokId);
            Assert.False(wave5.VerifyLocalSignedFriendToken(rawTok, out string reasonRevoked));
            Assert.Equal("revoked", reasonRevoked);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Wave5_HotConfigAndHtmlMarkdownConverter_PrioritizeLocalUserOverridesCleanly()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            using var doc = JsonDocument.Parse("""
            {
                "localFlagOverrides": {
                    "preferLiveKitSfuAbovePeers": "5",
                    "disabledScrapers": "legacy_test"
                }
            }
            """);
            wave5.UpdateConfig(doc.RootElement);
            var flags = wave5.GetEffectiveHotFlags();
            Assert.Equal("5", flags["preferLiveKitSfuAbovePeers"]);
            Assert.Equal("legacy_test", flags["disabledScrapers"]);

            string html = "<html><head><script>alert(1)</script></head><body><h1>Optimized Settings</h1><table><tr><td>Shadows</td><td>Medium</td></tr></table></body></html>";
            string md = Wave5CloudPerksAndEcosystemService.ConvertHtmlToCleanMarkdownLocal(html, "https://example.com/guide");
            Assert.DoesNotContain("alert(1)", md);
            Assert.Contains("# Optimized Settings", md);
            Assert.Contains("Shadows", md);
            Assert.Contains("Medium", md);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task UccCloudTurbo_SupportsZeroKeyVisionRouting_AndRespectsOfflineHeuristicToggle()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var router = new AiHybridRouterAndVisionService(runner);
            router.AttachCloudPartyAndGameContext(
                () => ("https://ucc.zuhal.dev", "rm_vis01", "room_secret_token_vision"),
                () => false);

            using var defaultPrivacyCfg = JsonDocument.Parse("""
            {
                "cloudRoutingEnabled": false,
                "lemonadeEnabled": false,
                "autoFallbackToCloudTurboWhenLocalUnloaded": true,
                "taskRoutes": { "vision": "cloud_then_local" }
            }
            """);
            router.UpdateConfig(defaultPrivacyCfg.RootElement);

            var visionTargets = await router.ResolveOrderedTargetsAsync("vision", 18080, hasLocalLlamaReady: false);
            Assert.Single(visionTargets);
            Assert.Equal("ucc_cloud_turbo", visionTargets[0].ProviderId);
            Assert.True(visionTargets[0].SupportsVision);
            Assert.Equal("ucc-turbo-vision", visionTargets[0].ModelName);
            Assert.Equal("https://ucc.zuhal.dev/api/room/rm_vis01/turbo/chat/completions", visionTargets[0].ChatEndpointUrl);

            // Offline heuristic mode forces 100% local pixel forensics with zero network calls
            using var offlineVisCfg = JsonDocument.Parse("""
            {
                "taskRoutes": { "vision": "offline_heuristic" }
            }
            """);
            router.UpdateConfig(offlineVisCfg.RootElement);
            var offlineTargets = await router.ResolveOrderedTargetsAsync("vision", 18080, hasLocalLlamaReady: false);
            Assert.Empty(offlineTargets);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task Wave5_OfflinePdfTextExtractor_ExtractsUncompressedAndFlateCompressedStreamsWithZeroCloudKeys()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            using var localOnlyCfg = JsonDocument.Parse("""{ "webExtractMode": "local_only" }""");
            wave5.UpdateConfig(localOnlyCfg.RootElement);

            // Build a synthetic multi-stream PDF containing both plain BT..ET and zlib /FlateDecode BT..ET streams
            byte[] rawOperators = Encoding.Latin1.GetBytes("BT /F1 12 Tf (DLSS Upscaling: Quality) Tj Td (Volumetric Fog: Medium) Tj ET");
            byte[] deflated;
            using (var ms = new MemoryStream())
            {
                using (var zs = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    zs.Write(rawOperators, 0, rawOperators.Length);
                }
                deflated = ms.ToArray();
            }

            using var pdfStream = new MemoryStream();
            void WriteAscii(string s) => pdfStream.Write(Encoding.Latin1.GetBytes(s));
            WriteAscii("%PDF-1.4\n1 0 obj << /Length 48 >>\nstream\nBT (Game Manual Graphics Guide) Tj ET\nendstream\nendobj\n");
            WriteAscii($"2 0 obj << /Filter /FlateDecode /Length {deflated.Length} >>\nstream\n");
            pdfStream.Write(deflated, 0, deflated.Length);
            WriteAscii("\nendstream\nendobj\n%%EOF\n");

            string pdfFile = Path.Combine(tmp, "sample_manual.pdf");
            await File.WriteAllBytesAsync(pdfFile, pdfStream.ToArray());

            var res = JsonSerializer.SerializeToElement(await wave5.ExtractPdfManualOrGuideMarkdownAsync(pdfFile, "CyberTest", importToOptimizer: false));
            Assert.True(res.GetProperty("ok").GetBoolean());
            Assert.True(res.GetProperty("usedLocalFallback").GetBoolean());
            Assert.Equal("local_offline_pdf_parser", res.GetProperty("provider").GetString());
            string md = res.GetProperty("markdown").GetString() ?? "";
            Assert.Contains("Game Manual Graphics Guide", md);
            Assert.Contains("DLSS Upscaling: Quality", md);
            Assert.Contains("Volumetric Fog: Medium", md);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Wave5_NewEcosystemFieldsAndGuardrails_MaskSecretsAndContainZeroHardcodedKeys()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4);

            using var cfg = JsonDocument.Parse("""
            {
                "anchorBrowserApiKey": "test_anchor_secret_value",
                "llamaCloudApiKey": "test_llama_secret_value",
                "resendApiKey": "test_resend_secret_value",
                "onePasswordCliEnabled": true,
                "onePasswordVaultPrefix": "op://UCC"
            }
            """);
            string statusJson = JsonSerializer.Serialize(wave5.UpdateConfig(cfg.RootElement));
            Assert.DoesNotContain("test_anchor_secret_value", statusJson);
            Assert.DoesNotContain("test_llama_secret_value", statusJson);
            Assert.DoesNotContain("test_resend_secret_value", statusJson);

            using var parsed = JsonDocument.Parse(statusJson);
            var c = parsed.RootElement.GetProperty("config");
            Assert.True(c.GetProperty("hasAnchorBrowserKey").GetBoolean());
            Assert.True(c.GetProperty("hasLlamaCloudKey").GetBoolean());
            Assert.True(c.GetProperty("hasResendKey").GetBoolean());
            Assert.True(c.GetProperty("onePasswordCliEnabled").GetBoolean());

            // Verify zero hardcoded tokens in cloud-relay/worker.js and modal_media_turbo.py
            string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\.."));
            foreach (var rel in new[] { @"cloud-relay\worker.js", @"cloud-relay\modal_media_turbo.py" })
            {
                string full = Path.Combine(repoRoot, rel);
                if (!File.Exists(full)) continue;
                string src = File.ReadAllText(full);
                Assert.False(Regex.IsMatch(src, @"\b(re_[A-Za-z0-9_]{20,}|llx-[A-Za-z0-9_-]{20,}|unkey_[A-Za-z0-9_]{20,}|gsk_[A-Za-z0-9]{20,}|ghp_[A-Za-z0-9]{20,})\b"),
                    $"Found hardcoded secret pattern in {rel}!");
            }
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public async Task Wave5_1PasswordDesktopVaultIntegration_HydratesAcrossAllSubsystemsAndNeverScrubsWithoutVerifiedSession()
    {
        string tmp = CreateIsolatedGameToolsDir();
        try
        {
            // 1. Verify vault name extraction & stdin JSON template generation (zero CLI arg leak!)
            Assert.Equal("UCC", Wave5CloudPerksAndEcosystemService.Extract1PasswordVaultName("op://UCC"));
            Assert.Equal("GameVault", Wave5CloudPerksAndEcosystemService.Extract1PasswordVaultName("op://GameVault/API"));

            string tplJson = Wave5CloudPerksAndEcosystemService.Build1PasswordApiCredentialTemplateJson("COHERE_API_KEY", "test_cohere_val_99");
            using (var tplDoc = JsonDocument.Parse(tplJson))
            {
                Assert.Equal("COHERE_API_KEY", tplDoc.RootElement.GetProperty("title").GetString());
                Assert.Equal("API_CREDENTIAL", tplDoc.RootElement.GetProperty("category").GetString());
                var firstField = tplDoc.RootElement.GetProperty("fields")[0];
                Assert.Equal("credential", firstField.GetProperty("id").GetString());
                Assert.Equal("CONCEALED", firstField.GetProperty("type").GetString());
                Assert.Equal("test_cohere_val_99", firstField.GetProperty("value").GetString());
            }

            // 2. Verify in-memory op://UCC hydration resolves seamlessly across Wave5, CloudParty (Upstash), AiHybridRouter (Cohere/OpenRouter/Cerebras), and Sentry!
            var runner = new ProcessRunner();
            var cloudParty = new CloudPartyAndSyncService(runner);
            var aiRouter = new AiHybridRouterAndVisionService(runner);
            var sentry = new SentryTelemetryAndUpdaterService(runner);
            var pcgw = new OptimizedGuideImportAndPcgwService(runner);
            var wave4 = new Wave4SemanticMediaAndHardwareService(runner);
            var wave5 = new Wave5CloudPerksAndEcosystemService(runner, cloudParty, pcgw, wave4, null, aiRouter, sentry);

            wave5.SetHydratedVaultSecretForTesting("ANCHOR_API_KEY", "hydrated_anchor_mem_only");
            wave5.SetHydratedVaultSecretForTesting("UPSTASH_REDIS_REST_TOKEN", "hydrated_upstash_mem_only");
            wave5.SetHydratedVaultSecretForTesting("COHERE_API_KEY", "hydrated_cohere_mem_only");
            wave5.SetHydratedVaultSecretForTesting("OPENROUTER_API_KEY", "hydrated_openrouter_mem_only");
            wave5.SetHydratedVaultSecretForTesting("CEREBRAS_API_KEY", "hydrated_cerebras_mem_only");
            wave5.SetHydratedVaultSecretForTesting("SENTRY_DSN", "https://pubkey123456@o999999.ingest.de.sentry.io/4500000001");

            // Disk configs remain 100% blank, yet all services see the in-memory hydrated secrets!
            var w5St = JsonSerializer.SerializeToElement(wave5.GetStatus());
            Assert.True(w5St.GetProperty("config").GetProperty("hasAnchorBrowserKey").GetBoolean());
            Assert.Equal(6, w5St.GetProperty("telemetry").GetProperty("opHydratedCount").GetInt32());

            var cpSt = JsonSerializer.SerializeToElement(cloudParty.GetStatus());
            Assert.True(cpSt.GetProperty("config").GetProperty("hasBackupKvToken").GetBoolean());

            using var enableCloudAi = JsonDocument.Parse("""
            {
                "routingMode": "cloud_only",
                "cloudRoutingEnabled": true,
                "cloudProviders": [
                    { "id": "cerebras", "enabled": true, "priority": 1 },
                    { "id": "cohere", "enabled": true, "priority": 2 },
                    { "id": "openrouter", "enabled": true, "priority": 3 }
                ]
            }
            """);
            aiRouter.UpdateConfig(enableCloudAi.RootElement);
            var routes = await aiRouter.ResolveOrderedTargetsAsync("chat", 18080, hasLocalLlamaReady: false);
            Assert.Contains(routes, r => r.ProviderId == "cerebras" && r.BearerToken == "hydrated_cerebras_mem_only");
            Assert.Contains(routes, r => r.ProviderId == "cohere" && r.BearerToken == "hydrated_cohere_mem_only");
            Assert.Contains(routes, r => r.ProviderId == "openrouter" && r.BearerToken == "hydrated_openrouter_mem_only");

            var sentrySt = JsonSerializer.SerializeToElement(sentry.GetTelemetryStatus());
            Assert.True(sentrySt.GetProperty("config").GetProperty("hasDsn").GetBoolean());
            Assert.True(sentrySt.GetProperty("config").GetProperty("dsnValid").GetBoolean());

            // 3. Safety invariant: if a plaintext key is saved on disk and ExportLocalSecretsTo1PasswordVaultAsync(scrub=true)
            // runs while 1Password Desktop CLI integration is not yet unlocked, zero disk keys may ever be lost/scrubbed!
            using var diskKeyDoc = JsonDocument.Parse("""{ "resendApiKey": "disk_resend_keep_safe_123" }""");
            wave5.UpdateConfig(diskKeyDoc.RootElement);
            _ = await wave5.ExportLocalSecretsTo1PasswordVaultAsync(scrubPlaintextFromDiskAfterSync: true);
            string rawDiskJson = await File.ReadAllTextAsync(Path.Combine(tmp, "ControlCenter", "wave5-cloud-perks-config.json"));
            Assert.Contains("disk_resend_keep_safe_123", rawDiskJson);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }
}
