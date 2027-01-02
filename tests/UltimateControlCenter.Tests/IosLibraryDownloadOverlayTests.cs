using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class IosLibraryDownloadOverlayTests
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
    public void IosDownloadOverlay_ImplementsConicProgressiveDarkToLightReveal_AndAllFourLibrariesSynthesizeActiveDownloads()
    {
        string repo = FindRepoRoot();

        // 1. IosDownloadOverlay.vue implements CSS @property --ucc-dl-pct + clockwise conic-gradient dark-to-light reveal
        string overlayPath = Path.Combine(repo, "ui-src", "src", "components", "IosDownloadOverlay.vue");
        Assert.True(File.Exists(overlayPath), "IosDownloadOverlay.vue must exist.");
        string overlaySrc = File.ReadAllText(overlayPath);
        Assert.Contains("@property --ucc-dl-pct", overlaySrc);
        Assert.Contains("conic-gradient", overlaySrc);
        Assert.Contains("--ucc-dl-veil", overlaySrc);
        Assert.Contains("--ucc-dl-ambient", overlaySrc);
        Assert.Contains("spin-indeterminate", overlaySrc);

        // 2. appStore.js synthesizes unmatched active downloads for game/film/tv/music and auto-saves Discover metadata on download start
        string storeSrc = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "appStore.js"));
        Assert.Contains("export function getUnmatchedActiveDownloadsForDomain(", storeSrc);
        Assert.Contains("export function cleanReleaseTitleForDisplay(", storeSrc);
        Assert.Contains("export async function ensureSavedLibraryOnDownloadStart(", storeSrc);
        Assert.Contains("domain === 'music'", storeSrc);

        // 3. App.vue accelerates download polling to 1800ms only when activeDownloadsCount > 0 (0 idle overhead)
        string appVueSrc = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "App.vue"));
        Assert.Contains("fastDlTimer", appVueSrc);
        Assert.Contains("1800", appVueSrc);

        // 4. All 4 Library views (Games, Movies, TV Series, Music) + Discover render IosDownloadOverlay and synthesize active downloads
        foreach (string relPath in new[]
        {
            Path.Combine("ui-src", "src", "views", "GamesStudioView.vue"),
            Path.Combine("ui-src", "src", "views", "CinemaTheaterView.vue"),
            Path.Combine("ui-src", "src", "components", "TvSeriesPanel.vue"),
            Path.Combine("ui-src", "src", "views", "MusicQobuzView.vue")
        })
        {
            string full = Path.Combine(repo, relPath);
            string vue = File.ReadAllText(full);
            Assert.Contains("IosDownloadOverlay", vue);
            if (Path.GetFileName(relPath) == "CinemaTheaterView.vue")
            {
                Assert.Contains("from '../stores/filmShelf'", vue);
                Assert.Contains("filmFacetPool.value", vue);
                string shelf = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "stores", "filmShelf.js"));
                Assert.Contains("getUnmatchedActiveDownloadsForDomain('film'", shelf);
                Assert.Contains("...liveDlFilms", shelf);
            }
            else Assert.Contains("getUnmatchedActiveDownloadsForDomain", vue);
        }

        string discoverVue = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "CloudDiscoveryView.vue"));
        Assert.Contains("IosDownloadOverlay", discoverVue);
        Assert.Contains("ensureSavedLibraryOnDownloadStart", discoverVue);
    }
}
