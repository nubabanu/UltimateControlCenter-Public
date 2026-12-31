using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class SystemControlPlaneTests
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
    public void RedactJsonSecrets_MasksApiKeysTokensWebhooksAndPreservesValidJson()
    {
        string raw = """
        {
          "qbittorrentUrl": "http://127.0.0.1:8080",
          "qbittorrentPassword": "super-secret-password",
          "openSubtitlesApiKey": "example-1",
          "gitHubToken": "example-2",
          "discordWebhookUrl": "https://discord.com/api/webhooks/123/secret",
          "safeSetting": "cockpit",
          "nested": {
            "groqKey": "example-3",
            "enabled": true
          }
        }
        """;

        string redacted = SystemControlPlaneService.RedactJsonSecrets(raw);
        Assert.DoesNotContain("super-secret-password", redacted);
        Assert.DoesNotContain("example-1", redacted);
        Assert.DoesNotContain("ghp_1234567890", redacted);
        Assert.DoesNotContain("gsk_abcdefghijklmnop", redacted);
        Assert.Contains("[REDACTED]", redacted);
        Assert.Contains("\"cockpit\"", redacted);

        using var parsed = JsonDocument.Parse(redacted);
        Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        Assert.Equal("http://127.0.0.1:8080", parsed.RootElement.GetProperty("qbittorrentUrl").GetString());
        Assert.Equal("[REDACTED]", parsed.RootElement.GetProperty("qbittorrentPassword").GetString());
    }

    [Fact]
    public void KnownConfigs_AreUniqueWhitelistedAndCoverCoreSystemSubsystems()
    {
        var ids = SystemControlPlaneService.KnownConfigs.Select(c => c.Id).ToList();
        Assert.True(ids.Count >= 18, $"Expected >=18 whitelisted inspectable configs, found {ids.Count}");
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("pc-profile", ids);
        Assert.Contains("user-customization", ids);
        Assert.Contains("watchers-config", ids);
        Assert.Contains("wave5-cloud-perks", ids);
        Assert.Contains("wave7-portability-studio", ids);
        Assert.Contains("notification-policy", ids);
    }

    [Fact]
    public void FiveFocusedSystemTabs_AreWiredAcrossAppSidebarStoreGamepadAndI18n()
    {
        string repo = FindRepoRoot();
        string appVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "App.vue"));
        string sidebarVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "SidebarNav.vue"));
        string storeJs = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "appStore.js"));
        string gpJs = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "composables", "useGamepad.js"));
        string i18nJs = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "composables", "useI18n.js"));

        foreach (var tabId in new[] { "tab-cleanup", "tab-setup", "tab-customize", "tab-doctor", "tab-manual" })
        {
            Assert.Contains($"'{tabId}'", appVue);
            Assert.Contains($"'{tabId}'", sidebarVue);
            Assert.Contains($"'{tabId}'", storeJs);
            Assert.Contains($"'{tabId}'", gpJs);
            Assert.Contains($"nav.{tabId}", i18nJs);
        }

        // Verify legacy tab-system backwards-compatible deep-link resolver stays wired
        Assert.Contains("resolveLegacySystemNavigation", storeJs);
    }

    [Fact]
    public void RtssVrrFramePacing_UsesDisplayAwareGlobalCapsZeroPassiveWaitAndPublicSafeRegexes()
    {
        // Owner presets
        Assert.Equal(230, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("4K240"));
        Assert.Equal(460, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("FHD480"));
        Assert.Equal(116, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("TV120"));

        // Any Friend-PC monitor refresh rate & resolution (60..540+ Hz)
        Assert.Equal(60, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_60HZ"));
        Assert.Equal(138, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_144HZ"));
        Assert.Equal(158, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_165HZ"));
        Assert.Equal(168, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_175HZ"));
        Assert.Equal(172, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_180HZ"));
        Assert.Equal(345, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_360HZ"));
        Assert.Equal(518, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("VRR_540HZ"));

        // Physics-locked per-game ceiling protection on arbitrary Friend-PC monitors
        Assert.Equal(60, NativeAutomationWatchersService.ResolvePerGameVrrCap(60, 60, 60, "VRR_165HZ", 158));      // Sonic / Manhunt 60 FPS lock
        Assert.Equal(120, NativeAutomationWatchersService.ResolvePerGameVrrCap(120, 120, 116, "VRR_165HZ", 158));  // Persona 5 / NieR 120 FPS ceiling
        Assert.Equal(96, NativeAutomationWatchersService.ResolvePerGameVrrCap(120, 120, 116, "VRR_100HZ", 96));    // Scales down on 100 Hz monitor
        Assert.Equal(158, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 230, 116, "VRR_165HZ", 158));  // Skyrim SE scales down on 165 Hz
        Assert.Equal(230, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 230, 116, "VRR_360HZ", 345));  // Skyrim SE capped at 230 on 360 Hz
        Assert.Equal(158, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 460, 116, "VRR_165HZ", 158));  // STRAFTAT gets 158 on 165 Hz
        Assert.Equal(518, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 460, 116, "VRR_540HZ", 518));  // STRAFTAT scales to 518 on 540 Hz

        // Toggle-OFF Uncap & Custom Global FPS Policy modes
        Assert.Equal(0, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("UNCAPPED_SAFE"));
        Assert.Equal(0, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("UNCAPPED_ALL"));
        Assert.Equal(300, NativeAutomationWatchersService.ExpectedGlobalVrrCapForToken("CUSTOM_300FPS"));
        Assert.Equal(0, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 460, 116, "UNCAPPED_SAFE", 0));   // Unlimited game uncaps to 0
        Assert.Equal(60, NativeAutomationWatchersService.ResolvePerGameVrrCap(60, 60, 60, "UNCAPPED_SAFE", 0));     // 60 FPS physics lock stays protected!
        Assert.Equal(0, NativeAutomationWatchersService.ResolvePerGameVrrCap(60, 60, 60, "UNCAPPED_ALL", 0));       // Full uncap overrides everything to 0
        Assert.Equal(120, NativeAutomationWatchersService.ResolvePerGameVrrCap(120, 120, 116, "CUSTOM_300FPS", 300)); // 120 physics lock protected under Custom 300
        Assert.Equal(300, NativeAutomationWatchersService.ResolvePerGameVrrCap(230, 460, 116, "CUSTOM_300FPS", 300)); // Unlimited game gets Custom 300

        var disabledCfg = new EqCinemaWatcherConfig { AutoRtssDisplaySync = false, RtssWhenDisabledMode = "uncapped_safe" };
        Assert.Equal("UNCAPPED_SAFE", NativeAutomationWatchersService.ResolveEffectiveRtssModeToken(disabledCfg, "4K240"));
        var customCfg = new EqCinemaWatcherConfig { AutoRtssDisplaySync = true, RtssVrrPolicyMode = "custom_fps", RtssCustomGlobalFps = 237 };
        Assert.Equal("CUSTOM_237FPS", NativeAutomationWatchersService.ResolveEffectiveRtssModeToken(customCfg, "4K240"));

        string repo = FindRepoRoot();
        string setRtssScript = File.ReadAllText(Path.Combine(repo, "scripts", "Set-RtssCaps.ps1"));
        Assert.Contains("$SysDir = $PSScriptRoot", setRtssScript);
        Assert.Contains("Get-UniversalVrrCap", setRtssScript);
        Assert.Contains("StandardGlobalKnown", setRtssScript);
        Assert.Contains("WantPassiveWait = 0", setRtssScript);
        Assert.Contains("UpdateProfiles", setRtssScript);

        // Bundled Friend-PC physics-safe RTSS template exists, parses cleanly, and has zero hardcoded drive paths
        string tplPath = Path.Combine(repo, "scripts", "templates", "rtss-caps.template.json");
        Assert.True(File.Exists(tplPath), "Bundled rtss-caps.template.json must exist for Friend PCs");
        string tplText = File.ReadAllText(tplPath);
        Assert.DoesNotMatch(@"[A-Za-z]:\\", tplText);
        using var tplDoc = JsonDocument.Parse(tplText);
        Assert.Equal(1, tplDoc.RootElement.GetProperty("schema").GetInt32());
        Assert.True(tplDoc.RootElement.GetProperty("caps").GetArrayLength() >= 45);

        // Verify Wave 7 path-rewrite regex explicitly protects Users\Public\Documents\GameTools-System
        string wave7 = File.ReadAllText(Path.Combine(repo, "src", "Services", "Wave7PortabilityAndSelfHealingService.cs"));
        Assert.Contains("(?!Public\\\\)", wave7);
    }
}
