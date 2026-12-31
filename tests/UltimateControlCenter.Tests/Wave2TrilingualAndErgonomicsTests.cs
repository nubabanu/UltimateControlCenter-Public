using System.IO;
using Xunit;

namespace UltimateControlCenter.Tests;

public class Wave2TrilingualAndErgonomicsTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void UseI18n_ContainsEnglishTurkishGermanDictionariesAndLosslessWeakMapEngine()
    {
        string i18nPath = Path.Combine(FindRepoRoot(), "ui-src", "src", "composables", "useI18n.js");
        Assert.True(File.Exists(i18nPath), "useI18n.js missing");
        string js = File.ReadAllText(i18nPath);
        Assert.Contains("code: 'en'", js);
        Assert.Contains("code: 'tr'", js);
        Assert.Contains("code: 'de'", js);
        Assert.Contains("new WeakMap()", js);
        Assert.Contains("export function startDomI18nEngine()", js);
    }

    [Fact]
    public void PowerCockpitDefaultEverywhere_And_GlassStudioRibbonsAndQuickDocksWired()
    {
        string repo = FindRepoRoot();
        string wiz = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "FirstRunWizardModal.vue"));
        Assert.Contains("chooseMode('cockpit')", wiz);
        Assert.Contains("SUPPORTED_LANGS", wiz);

        string cinema = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "CinemaTheaterView.vue"));
        Assert.Contains("<GlassStudioRibbon", cinema);
        Assert.Contains("poster-quick-dock", cinema);
        Assert.Contains("showPosterQuickMenu", cinema);
        Assert.Contains("ucc-shimmer-grid", cinema);

        string games = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "views", "GamesStudioView.vue"));
        Assert.Contains("poster-quick-dock", games);
        Assert.Contains("showPosterQuickMenu", games);
        Assert.Contains("ucc-shimmer-grid", games);

        string tv = File.ReadAllText(Path.Combine(repo, "ui-src", "src", "components", "TvSeriesPanel.vue"));
        Assert.Contains("<GlassStudioRibbon", tv);
        Assert.Contains("poster-quick-dock", tv);
        Assert.Contains("showPosterQuickMenu", tv);
    }

    [Fact]
    public void AppShell_LazyLoadsGlobalModalsAndMountsConfirmAndContextMenu()
    {
        string appVue = File.ReadAllText(Path.Combine(FindRepoRoot(), "ui-src", "src", "App.vue"));
        Assert.Contains("defineAsyncComponent", appVue);
        Assert.Contains("<ConfirmDialogModal", appVue);
        Assert.Contains("<CardContextMenu", appVue);
        Assert.Contains("startDomI18nEngine()", appVue);
    }
}
