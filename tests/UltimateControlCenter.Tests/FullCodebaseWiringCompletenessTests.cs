using System.Text;
using System.Text.RegularExpressions;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class FullCodebaseWiringCompletenessTests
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
    public void EveryFrontendApiCall_MatchesAMappedCSharpOrWorkerRoute()
    {
        string root = FindRepoRoot();
        var routeBases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string csFile in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string txt = File.ReadAllText(csFile);
            foreach (Match m in Regex.Matches(txt, @"Map(?:Get|Post|Put|Delete)\(\s*""([^""]+)"""))
            {
                string route = m.Groups[1].Value;
                routeBases.Add(route.TrimEnd('/'));
                string beforeParam = route.Split('{')[0].TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(beforeParam))
                    routeBases.Add(beforeParam);
            }
        }

        string workerTxt = File.ReadAllText(Path.Combine(root, "cloud-relay", "worker.js"));
        var missing = new List<string>();

        foreach (string uiFile in Directory.EnumerateFiles(Path.Combine(root, "ui-src", "src"), "*.*", SearchOption.AllDirectories))
        {
            if (!uiFile.EndsWith(".vue", StringComparison.OrdinalIgnoreCase) &&
                !uiFile.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                continue;

            string txt = File.ReadAllText(uiFile);
            string rel = Path.GetRelativePath(root, uiFile);
            foreach (Match m in Regex.Matches(txt, @"['""`](/api/[a-zA-Z0-9_\-\./]+)"))
            {
                string p = m.Groups[1].Value.TrimEnd('/');
                if (p.Equals("/api", StringComparison.OrdinalIgnoreCase)) continue;

                bool matched = routeBases.Any(b =>
                    p.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                    p.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase) ||
                    b.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase));

                if (!matched && !workerTxt.Contains(p, StringComparison.OrdinalIgnoreCase))
                {
                    missing.Add($"{p} (in {rel})");
                }
            }
        }

        Assert.True(missing.Count == 0, "Unmapped frontend /api/ calls found:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void EveryDispatchedRefreshEvent_AndEveryLiveEventBusRefreshTarget_IsWiredEndToEnd()
    {
        string root = FindRepoRoot();
        var uiBuilder = new StringBuilder();
        foreach (string uiFile in Directory.EnumerateFiles(Path.Combine(root, "ui-src", "src"), "*.*", SearchOption.AllDirectories))
        {
            if (uiFile.EndsWith(".vue", StringComparison.OrdinalIgnoreCase) ||
                uiFile.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
            {
                uiBuilder.AppendLine(File.ReadAllText(uiFile));
            }
        }
        string allUi = uiBuilder.ToString();

        var dispatched = Regex.Matches(allUi, @"CustomEvent\(\s*['""](ucc-refresh-[a-zA-Z0-9_\-]+)['""]")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var listened = Regex.Matches(allUi, @"addEventListener\(\s*['""](ucc-refresh-[a-zA-Z0-9_\-]+)['""]")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);

        var unheard = dispatched.Except(listened).OrderBy(x => x).ToList();
        Assert.True(unheard.Count == 0, "Dispatched ucc-refresh-* CustomEvents with zero listeners: " + string.Join(", ", unheard));

        var csTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string csFile in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            string txt = File.ReadAllText(csFile);
            foreach (Match m in Regex.Matches(txt, @"refreshTargets\s*[:=]\s*(?:new\[\]\s*\{|new\s+List<string>\s*\{)([^\}]+)\}"))
            {
                foreach (Match tm in Regex.Matches(m.Groups[1].Value, @"""([a-zA-Z0-9_\-]+)"""))
                    csTargets.Add(tm.Groups[1].Value.ToLowerInvariant());
            }
        }

        string storeTxt = File.ReadAllText(Path.Combine(root, "ui-src", "src", "stores", "appStore.js"));
        var handledTargets = Regex.Matches(storeTxt, @"t\s*===\s*'([a-zA-Z0-9_\-]+)'")
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var unhandled = csTargets.Except(handledTargets).OrderBy(x => x).ToList();
        Assert.True(unhandled.Count == 0, "Unhandled LiveEventBus refreshTargets in appStore.js: " + string.Join(", ", unhandled));
    }

    [Fact]
    public void NavigationSubTabs_Badges_StreamlinedMode_AndFrontendMismatches_AreWiredAndGuarded()
    {
        string root = FindRepoRoot();
        string storeTxt = File.ReadAllText(Path.Combine(root, "ui-src", "src", "stores", "appStore.js"));
        string gamesHub = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "GamesHubView.vue"));
        string collections = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "CollectionsHubView.vue"));
        string jukebox = File.ReadAllText(Path.Combine(root, "ui-src", "src", "composables", "useJukebox.js"));
        string catalog = File.ReadAllText(Path.Combine(root, "ui-src", "src", "data", "toolsCatalog.js"));
        string downloads = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "DownloadsCenterView.vue"));

        Assert.Contains("v-else", gamesHub);
        Assert.Contains("/api/vortex/overview", storeTxt);
        Assert.Contains("/api/quick-hub", storeTxt);
        Assert.Contains("/api/updates/dashboard", storeTxt);
        Assert.Contains("loadTvSeries(true)", storeTxt);
        Assert.Contains("completionStatus", collections);
        Assert.Contains("store.dash?.isGameActive", jukebox);
        Assert.Contains("instrumentalPath", jukebox);
        Assert.Contains("/api/system-control/rtss-vrr/sync", catalog);
        Assert.Contains("/api/downloads/qbittorrent/enable-webui", downloads);
        Assert.DoesNotContain("inventory?channel=all&force=1", downloads);

        int cockpitUsages = Directory.EnumerateFiles(Path.Combine(root, "ui-src", "src"), "*.vue", SearchOption.AllDirectories)
            .Sum(f => Regex.Matches(File.ReadAllText(f), @"cockpit-only").Count);
        Assert.True(cockpitUsages >= 5, $"Expected .cockpit-only across multiple views, found {cockpitUsages}.");
    }

    [Fact]
    public void UpsertEqualizerApoDeviceInclude_PreservesParentheses_AndUpdatesTargetDeviceOnExistingInclude()
    {
        var (changed1, cfg1) = AudioAndMicService.UpsertEqualizerApoDeviceInclude(
            "Preamp: 0 dB",
            "hesuvi-cinematic.txt",
            "Lautsprecher (Realtek(R) Audio)");
        Assert.True(changed1);
        Assert.Contains("Device: Lautsprecher (Realtek(R) Audio)", cfg1);
        Assert.Contains("Include: hesuvi-cinematic.txt", cfg1);
        Assert.Contains("Device: all", cfg1);

        var (changed2, cfg2) = AudioAndMicService.UpsertEqualizerApoDeviceInclude(
            cfg1,
            "hesuvi-cinematic.txt",
            "Headphones (beyerdynamic MMX 330 PRO)");
        Assert.True(changed2);
        Assert.Contains("Device: Headphones (beyerdynamic MMX 330 PRO)", cfg2);
        Assert.DoesNotContain("Device: Lautsprecher (Realtek(R) Audio)", cfg2);
    }

    [Fact]
    public void ResolveSafeAudioFileStream_AllowsValidAudioAndInstrumentalSidecars_AndRejectsDisguisedBinaries()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ucc_filestream_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var runner = new ProcessRunner();
            var svc = new CollectionsAndMusicDlService(runner);

            string validStem = Path.Combine(tempDir, "Song.instrumental.mp3");
            File.WriteAllBytes(validStem, new byte[] { 0x49, 0x44, 0x33, 0x04, 0x00, 0x00, 0x00, 0x00 });
            var (fpOk, mimeOk) = svc.ResolveSafeAudioFileStream(validStem);
            Assert.Equal(Path.GetFullPath(validStem), fpOk);
            Assert.Equal("audio/mpeg", mimeOk);

            string disguisedPe = Path.Combine(tempDir, "FakeTrack.mp3");
            File.WriteAllBytes(disguisedPe, new byte[] { (byte)'M', (byte)'Z', 0x90, 0x00, 0x03, 0x00 });
            var (fpPe, _) = svc.ResolveSafeAudioFileStream(disguisedPe);
            Assert.Null(fpPe);

            string nonAudio = Path.Combine(tempDir, "Readme.txt");
            File.WriteAllText(nonAudio, "hello");
            var (fpTxt, _) = svc.ResolveSafeAudioFileStream(nonAudio);
            Assert.Null(fpTxt);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LemonadeKvCacheAndParallelSlots_AreAppliedToLaunchArgsAndChatPayloads()
    {
        var cfg = new AiHybridRouterConfig
        {
            LemonadeReuseKvCache = true,
            LemonadeParallelSlots = 4,
            LemonadeModel = "Qwen3.6-35B-A3B"
        };
        string args = AiHybridRouterAndVisionService.BuildLemonadeLaunchArgs(cfg);
        Assert.Contains("--parallel 4", args);
        Assert.Contains("--cache-reuse", args);

        var singleSlotPayload = new Dictionary<string, object?>();
        AiHybridRouterAndVisionService.ApplyLemonadeChatPayloadOptions(singleSlotPayload, reuseKvCache: true, parallelSlots: 1);
        Assert.Equal(true, singleSlotPayload["cache_prompt"]);
        Assert.Equal(0, singleSlotPayload["slot_id"]);

        var multiSlotPayload = new Dictionary<string, object?>();
        AiHybridRouterAndVisionService.ApplyLemonadeChatPayloadOptions(multiSlotPayload, reuseKvCache: false, parallelSlots: 4);
        Assert.Equal(false, multiSlotPayload["cache_prompt"]);
        Assert.False(multiSlotPayload.ContainsKey("slot_id"));
    }

    [Fact]
    public void TrilingualExtendedCatalog_EdgeDemucs_EdgeReleaseCache_AndCanary_AreWiredEndToEnd()
    {
        string root = FindRepoRoot();
        string extCatalog = File.ReadAllText(Path.Combine(root, "ui-src", "src", "locales", "i18nExtendedCatalog.js"));
        string trCatalog = File.ReadAllText(Path.Combine(root, "ui-src", "src", "locales", "i18nCatalogTr.js"));
        string deCatalog = File.ReadAllText(Path.Combine(root, "ui-src", "src", "locales", "i18nCatalogDe.js"));
        string useI18n = File.ReadAllText(Path.Combine(root, "ui-src", "src", "composables", "useI18n.js"));
        string workerJs = File.ReadAllText(Path.Combine(root, "cloud-relay", "worker.js"));
        string wranglerJsonc = File.ReadAllText(Path.Combine(root, "cloud-relay", "wrangler.jsonc"));
        string wave5Cs = File.ReadAllText(Path.Combine(root, "src", "Services", "Wave5CloudPerksAndEcosystemService.cs"));

        int totalEntries =
            Regex.Matches(extCatalog, @"^\s*""[^""]+"":\s*""[^""]+""", RegexOptions.Multiline).Count +
            Regex.Matches(trCatalog, @"^\s*""[^""]+"":\s*""[^""]+""", RegexOptions.Multiline).Count +
            Regex.Matches(deCatalog, @"^\s*""[^""]+"":\s*""[^""]+""", RegexOptions.Multiline).Count;
        Assert.True(totalEntries >= 12500, $"Expected >=12500 combined TR+DE extended UI translations across split catalogs, found {totalEntries}.");
        Assert.Contains("EXTENDED_PHRASES", useI18n);
        Assert.Contains("TRANSLATABLE_ATTRS", useI18n);

        Assert.Contains("cloudflare-edge-cache", workerJs);
        Assert.Contains("cloudflare-r2", workerJs);
        Assert.Contains("/turbo/demucs", workerJs);
        Assert.Contains("hf-zerogpu-uvr-mdx-hq3", workerJs);
        Assert.Contains("/turbo/translate", workerJs);
        Assert.Contains("/api/canary", workerJs);
        Assert.Contains("async scheduled(", workerJs);
        Assert.Contains("getRoomStub(", workerJs);
        Assert.Contains("0 */6 * * *", wranglerJsonc);

        Assert.Contains("/turbo/demucs", wave5Cs);
        Assert.Contains("TranslateStringsOrSubtitleAsync", wave5Cs);
    }
}
