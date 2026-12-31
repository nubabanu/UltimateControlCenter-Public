using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class TelemetryLeaderboardCompletenessTests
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
    public void ParseStorageRequirementGb_ParsesSteamSsdMbAndPcgwWithoutMatchingRamOrVram()
    {
        const string witcher3Html = "<strong>Minimum:</strong><ul class=\"bb_ul\"><li><strong>Memory:</strong> 12 GB RAM</li><li><strong>Storage:</strong> 60 SSD GB available space</li><li><strong>Additional Notes:</strong> VRAM 6 GB</li></ul>";
        Assert.Equal(60.0, MetadataEnrichmentService.ParseStorageRequirementGb(witcher3Html));

        const string dyingLightHtml = "<li><strong>Hard Drive:</strong> 40 GB free space</li>";
        Assert.Equal(40.0, MetadataEnrichmentService.ParseStorageRequirementGb(dyingLightHtml));

        const string towerFallHtml = "<li><strong>Storage:</strong> 400 MB available space</li>";
        Assert.Equal(0.39, MetadataEnrichmentService.ParseStorageRequirementGb(towerFallHtml));

        const string pcgwText = "{{ii}} The game takes 56.73 GBs of Disk space.";
        Assert.Equal(56.73, MetadataEnrichmentService.ParseStorageRequirementGb(pcgwText));

        const string ramVramOnly = "<li><strong>Memory:</strong> 16 GB RAM</li><li><strong>VRAM:</strong> 8 GB VRAM or higher</li>";
        Assert.Equal(0, MetadataEnrichmentService.ParseStorageRequirementGb(ramVramOnly));
    }

    [Fact]
    public void IsStrictMetacriticTitleMatch_PreventsPartialAndExpansionCollisions()
    {
        Assert.True(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Besiege", "Besiege"));
        Assert.False(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Besiege", "Besieger"));

        Assert.True(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Conqueror's Blade", "Conqueror's Blade"));
        Assert.False(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Conqueror's Blade", "Age of Empires II: The Conquerors Expansion"));

        Assert.True(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Dying Light 2", "Dying Light 2 Stay Human"));
        Assert.False(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("Dying Light 2", "Dying Light 2 Stay Human: Bloody Ties"));

        Assert.True(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("HELLDIVERS 2", "Helldivers 2"));
        Assert.False(MetadataEnrichmentService.IsStrictMetacriticTitleMatch("HELLDIVERS 2", "Helldivers"));
    }

    [Fact]
    public void PlaceholderStoreTitles_AreDetectedAndResolvedToCanonicalTitles()
    {
        Assert.True(MetadataEnrichmentService.IsPlaceholderStoreTitle("Game Migrated to Another Steam Page"));
        Assert.True(MetadataEnrichmentService.IsPlaceholderStoreTitle("App 905370"));
        Assert.False(MetadataEnrichmentService.IsPlaceholderStoreTitle("Counter-Strike 2"));
        Assert.Equal("Conqueror's Blade", MetadataEnrichmentService.ResolveKnownMigratedSteamTitle("905370"));
    }

    [Fact]
    public void ParseSteamCommunityAchievementPayload_HandlesClassicXmlAndModernEscapedSsrHtml()
    {
        const string xmlSample = """
            <playerstats>
              <achievements>
                <achievement closed="1"><apiname>DRG_ACH_01</apiname><unlockTimestamp>1701000000</unlockTimestamp></achievement>
                <achievement closed="1"><apiname>DRG_ACH_02</apiname><unlockTimestamp>1702000000</unlockTimestamp></achievement>
                <achievement closed="0"><apiname>DRG_ACH_03</apiname><unlockTimestamp>0</unlockTimestamp></achievement>
              </achievements>
            </playerstats>
            """;

        bool okXml = AchievementsAndJournalService.ParseSteamCommunityAchievementPayload(
            xmlSample, out int uXml, out int tXml, out var apisXml);
        Assert.True(okXml);
        Assert.Equal(2, uXml);
        Assert.Equal(3, tXml);
        Assert.Equal(1701000000L, apisXml["DRG_ACH_01"]);
        Assert.False(apisXml.ContainsKey("DRG_ACH_03"));

        const string ssrTwoTableSample = """
            <div data-hydrate="{&quot;achievements&quot;:[{&quot;internal_key&quot;:257,&quot;api_name&quot;:&quot;ACH_1&quot;,&quot;name&quot;:&quot;Flight of the Crane&quot;},{&quot;internal_key&quot;:258,&quot;api_name&quot;:&quot;ACH_2&quot;,&quot;name&quot;:&quot;Locked&quot;}],&quot;state&quot;:{&quot;257&quot;:{&quot;internal_key&quot;:257,&quot;unlocked&quot;:true,&quot;unlock_time&quot;:1491057545},&quot;258&quot;:{&quot;internal_key&quot;:258,&quot;unlocked&quot;:false,&quot;unlock_time&quot;:0}}}"></div>
            """;

        bool okSsr = AchievementsAndJournalService.ParseSteamCommunityAchievementPayload(
            ssrTwoTableSample, out int uSsr, out int tSsr, out var apisSsr);
        Assert.True(okSsr);
        Assert.Equal(1, uSsr);
        Assert.Equal(2, tSsr);
        Assert.Equal(1491057545L, apisSsr["ACH_1"]);
        Assert.False(apisSsr.ContainsKey("ACH_2"));
    }

    [Fact]
    public void MlStatsBayesianRating_RequiresPositiveVoteCount()
    {
        string mlPath = Path.Combine(FindRepoRoot(), "ui-src", "src", "utils", "mlStats.js");
        string src = File.ReadAllText(mlPath);
        Assert.Contains("if (!Number.isFinite(votes) || votes <= 0) return 0;", src);
    }

    [Fact]
    public void DownloadsQueueAndTvSeriesBadge_HaveNoDuplicateHeroCardOrDoubleCountOrBlockingPoll()
    {
        string root = FindRepoRoot();

        string dlView = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "DownloadsCenterView.vue"));
        Assert.DoesNotContain("v-if=\"heroRow\"", dlView);
        Assert.Contains("Promise.allSettled([", dlView);
        Assert.Contains("watch(totalSpeedMbps", dlView);
        Assert.Contains("/api/downloads/handoff-to-qbit", dlView);
        Assert.Contains("const isTv = /\\bS\\d{1,2}(?:E\\d{1,3})?\\b", dlView);

        string sidebar = File.ReadAllText(Path.Combine(root, "ui-src", "src", "components", "SidebarNav.vue"));
        Assert.Contains("const tvBadge = computed(", sidebar);
        Assert.Contains("{ id: 'tab-tvseries', icon: 'tv', label: t('nav.tab-tvseries', 'TV Series'), badge: tvBadge.value, color: 'var(--indigo)' }", sidebar);

        string appStore = File.ReadAllText(Path.Combine(root, "ui-src", "src", "stores", "appStore.js"));
        Assert.Contains("loadTvSeries(false)", appStore);
        Assert.Contains("domain === 'tv'", appStore);
        Assert.Contains("const directAct = (d?.directDownloads || []).filter(x => String(x.state || '').toLowerCase() === 'downloading').length;", appStore);

        string dlService = File.ReadAllText(Path.Combine(root, "src", "Services", "DownloadsTrackerService.cs"));
        Assert.DoesNotContain("directItems.Count(d => d.State == \"downloading\") + activeHydraCount", dlService);
        Assert.Contains("bool qbLiveNow = ActiveProcessSnapshotService.IsProcessRunning(\"qbittorrent\"", dlService);
        Assert.Contains("HandoffMonoTorrentJobToQbittorrentAsync", dlService);
    }

    [Fact]
    public void UnifiedDiscoverAndEntertainmentSorts_EliminateDuplicateToolbarsAndSupportServerOldestFirstAndLibraryParity()
    {
        string root = FindRepoRoot();

        string discView = File.ReadAllText(Path.Combine(root, "ui-src", "src", "views", "CloudDiscoveryView.vue"));
        Assert.DoesNotContain("onFilmToolbarSortChange", discView);
        Assert.DoesNotContain("Sort: Toolbar / Server Order", discView);
        Assert.Contains("const filmServerParams = computed(", discView);
        Assert.Contains("const tvServerParams = computed(", discView);
        Assert.Contains("const gameServerParams = computed(", discView);
        Assert.Contains("const musicServerParams = computed(", discView);
        Assert.Contains("sortBy: sp.sort", discView);
        Assert.Contains("sortOrder: sp.order", discView);

        string schemas = File.ReadAllText(Path.Combine(root, "ui-src", "src", "utils", "facetSchemas.js"));
        Assert.Contains("key: 'year_asc', label: 'Oldest First (Year ↑)', forceDir: 'asc'", schemas);
        Assert.Contains("serverHandlesPlainTerms: true", schemas);
        Assert.Contains("scope: 'films_discover'", schemas);
        Assert.Contains("scope: 'tv_discover'", schemas);
        Assert.Contains("scope: 'games_discover'", schemas);
        Assert.Contains("scope: 'music_discover'", schemas);

        string facetBar = File.ReadAllText(Path.Combine(root, "ui-src", "src", "components", "UniversalFacetBar.vue"));
        Assert.Contains("return asc ? 'Oldest' : 'Newest';", facetBar);
        Assert.Contains("function onSortChanged()", facetBar);

        string tasteSvc = File.ReadAllText(Path.Combine(root, "src", "Services", "TasteDiscoveryAndSpaceService.cs"));
        Assert.Contains("if ((rawSortKey == \"year\" || minYear > 0 || maxYear > 0) && year <= 0) continue;", tasteSvc);
        Assert.Contains("SearchMusicDiscoveryAsync(string query, int limit = 48, int offset = 0, string sortBy = \"popularity\", string orderBy = \"desc\")", tasteSvc);

        string tvSvc = File.ReadAllText(Path.Combine(root, "src", "Services", "TvSeriesService.cs"));
        Assert.Contains("e.Raw.YearNum <= 0 ? 1 : 0", tvSvc);

        string hydraSvc = File.ReadAllText(Path.Combine(root, "src", "Services", "HydraAndSteamService.cs"));
        Assert.Contains("\"year\" or \"releasedate\" or \"release_date\" => \"releaseDate\"", hydraSvc);
        Assert.Contains("\"title\" or \"name\" or \"alphabetical\" => \"alphabetical\"", hydraSvc);
    }
}
