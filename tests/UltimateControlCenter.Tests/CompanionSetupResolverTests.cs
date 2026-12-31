using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class CompanionSetupResolverTests
{
    [Fact]
    public void FindMatchingAssetsInReleasesJson_HandlesMetadataLatestAndFallsBackToReleaseArray()
    {
        // Reproduces real ggml-org/llama.cpp v1.2.0 issue where /releases/latest only has nightly-tag.txt
        string metadataLatest = """
        {
          "tag_name": "v1.2.0",
          "draft": false,
          "assets": [
            { "name": "nightly-tag.txt", "browser_download_url": "https://example.com/nightly-tag.txt" }
          ]
        }
        """;
        var latestHits = CompanionSetupService.FindMatchingAssetsInReleasesJson(metadataLatest, @"(?i)bin-win-vulkan-x64\.zip$");
        Assert.Empty(latestHits);

        // And verifies walking /releases?per_page=15 skips draft/empty releases and picks the newest real Vulkan binary!
        string releaseList = """
        [
          {
            "tag_name": "b13716",
            "draft": false,
            "assets": []
          },
          {
            "tag_name": "b13721-draft",
            "draft": true,
            "assets": [
              { "name": "llama-b13721-bin-win-vulkan-x64.zip", "browser_download_url": "https://example.com/draft.zip" }
            ]
          },
          {
            "tag_name": "b13721",
            "draft": false,
            "prerelease": true,
            "assets": [
              { "name": "llama-b13721-bin-win-cpu-x64.zip", "browser_download_url": "https://example.com/cpu.zip" },
              { "name": "llama-b13721-bin-win-vulkan-x64.zip", "browser_download_url": "https://example.com/vulkan.zip" }
            ]
          }
        ]
        """;
        var arrayHits = CompanionSetupService.FindMatchingAssetsInReleasesJson(releaseList, @"(?i)bin-win-vulkan-x64\.zip$");
        Assert.Single(arrayHits);
        Assert.Equal("b13721", arrayHits[0].Tag);
        Assert.Equal("llama-b13721-bin-win-vulkan-x64.zip", arrayHits[0].AssetName);
        Assert.Equal("https://example.com/vulkan.zip", arrayHits[0].DownloadUrl);
    }

    [Fact]
    public void StarterPacks_AllFourCuratedPacksContainValidUniqueToolIds()
    {
        Assert.True(CompanionSetupService.StarterPacks.Length >= 4);
        var packIds = CompanionSetupService.StarterPacks.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("essentials", packIds);
        Assert.Contains("friends", packIds);
        Assert.Contains("sim_controllers", packIds);
        Assert.Contains("audiophile_hdr", packIds);

        var essentials = CompanionSetupService.StarterPacks.First(p => p.Id == "essentials");
        Assert.Contains("mpv", essentials.ToolIds);
        Assert.Contains("llamacpp", essentials.ToolIds);
        Assert.Contains("rtss", essentials.ToolIds);

        var friends = CompanionSetupService.StarterPacks.First(p => p.Id == "friends");
        Assert.Contains("tailscale", friends.ToolIds);
    }

    [Fact]
    public void Guardrail_CompanionSetupServiceContainsNoHardcodedOwnerDrivePaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string src = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Services", "CompanionSetupService.cs"));
        Assert.DoesNotContain(@"D:\RebuildKit", src, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"D:\gpu-runs", src, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ParseWingetUpgradeMapByKnownIds_HandlesLocalizedHeadersAndParentheticalVersions_AndSkipsUpToDate7Zip()
    {
        string sampleGermanWingetUpgradeOutput = @"
Name                                            ID                                     Version                         Verfügbar       Quelle
---------------------------------------------------------------------------------------------------------------------------------------------
LGTV Companion                                  JPersson77.LGTVCompanion               5.7.0                           6.0.0           winget
Special K                                       SpecialK.SpecialK                      26.12.22.1 (Frosted K 9403a2b8) 26.12.24.7      winget
Ubisoft Connect                                 Ubisoft.Connect                        < 175.4.0.13459                 175.4.0.13459   winget
Vortex                                          NexusMods.Vortex                       2.11.0                          2.12.0          winget
32 Aktualisierungen verfügbar.
";
        var map = CompanionSetupService.ParseWingetUpgradeMapByKnownIds(
            sampleGermanWingetUpgradeOutput,
            new[] { "7zip.7zip", "JPersson77.LGTVCompanion", "SpecialK.SpecialK", "NexusMods.Vortex" });

        Assert.False(map.ContainsKey("7zip.7zip"));
        Assert.Equal(("5.7.0", "6.0.0"), map["JPersson77.LGTVCompanion"]);
        Assert.Equal(("26.12.22.1 (Frosted K 9403a2b8)", "26.12.24.7"), map["SpecialK.SpecialK"]);
        Assert.Equal(("2.11.0", "2.12.0"), map["NexusMods.Vortex"]);
    }

    [Fact]
    public void Guardrail_CompanionAndModUpdatersUseWingetUpgrade_ConditionalUpdateButton_AndInvalidateCaches()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string repo = dir!.FullName;

        string compSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "CompanionSetupService.cs"));
        Assert.Contains("isUpgrade ? \"upgrade\" : \"install\"", compSvc);

        string compVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "CompanionSetupCard.vue"));
        Assert.Contains("v-if=\"canUpgrade.some(t => t.id === item.id)\"", compVue);
        Assert.DoesNotContain(">Upd</button>", compVue);

        string hdrSvc = File.ReadAllText(Path.Combine(repo, "src", "Services", "HdrGuardAndModUpdaterService.cs"));
        Assert.Contains("InvalidateModUpdatesCache();", hdrSvc);
    }
}
