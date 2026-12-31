using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class MaintenanceCenterTests
{
    [Theory]
    [InlineData("portable", "portable", true)]
    [InlineData("portable", "portable/settings", true)]
    [InlineData("portable/ControlCenter", "portable", true)]
    [InlineData("portable/ControlCenter/app", "portable", false)]
    [InlineData("portable", "portable-other", false)]
    public void UpdatesKeepSettingsOutsideTheSwap(string app, string settings, bool blocked) =>
        Assert.Equal(blocked, SentryTelemetryAndUpdaterService.UpdateOverlapsSettings(app, settings));

    [Fact]
    public void SnapshotRotationKeepsManualBackupsAndIgnoresIncompleteAttempts()
    {
        var root = Directory.CreateTempSubdirectory("ucc-snapshots-");
        try
        {
            for (int i = 0; i < 33; i++)
            {
                var dir = root.CreateSubdirectory($"ckpt_{i:D3}");
                File.WriteAllText(Path.Combine(dir.FullName, "manifest.json"), JsonSerializer.Serialize(new
                {
                    reason = i == 0 ? "manual" : "automatic",
                    failed = i == 32 ? new[] { "broken" } : Array.Empty<string>()
                }));
            }
            var expired = SystemControlPlaneService.ExpiredAutomaticSnapshots(root.FullName, "", null);
            Assert.Equal("ckpt_001", Path.GetFileName(Assert.Single(expired)));
            Assert.Empty(SystemControlPlaneService.ExpiredAutomaticSnapshots(root.FullName, "", "ckpt_001"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SafeMode_FlagIsReversibleAndCommandLineWorks()
    {
        var root = Directory.CreateTempSubdirectory("ucc-safe-");
        try
        {
            Assert.False(MaintenanceCenter.IsSafeLaunch([], root.FullName));
            Assert.True(MaintenanceCenter.IsSafeLaunch(["--safe-mode"], root.FullName));
            MaintenanceCenter.ScheduleSafeStart(root.FullName, true);
            Assert.True(MaintenanceCenter.IsSafeLaunch([], root.FullName));
            MaintenanceCenter.ScheduleSafeStart(root.FullName, false);
            Assert.False(MaintenanceCenter.IsSafeLaunch([], root.FullName));
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("/api/gpu/profile")]
    [InlineData("/api/display/full/mode/")]
    [InlineData("/api/devices/input/apply")]
    [InlineData("/api/ecosystem/updater/apply")]
    [InlineData("/api/ecosystem/updater/rollback")]
    [InlineData("/api/system-control/companions/verify-repair")]
    public void ImportantChangesAreBackedUp(string path) => Assert.NotNull(MaintenanceCenter.BeforeChange(path));

    [Theory]
    [InlineData("/api/system/ui-prefs")]
    [InlineData("/api/system-control/checkpoints/create")]
    [InlineData("/api/ecosystem/updater/status")]
    public void RoutineRequestsDoNotConsumeBackupSlots(string path) => Assert.Null(MaintenanceCenter.BeforeChange(path));

    [Fact]
    public void Upgrade_DefaultSourceMigratesAndCustomSourcesSurvive()
    {
        var old = new SelfUpdaterConfig { SourceMode = "cloudflare_portal", GitHubRepo = "nubabanu/" + "UltimateControlCenter" };
        SentryTelemetryAndUpdaterService.MigrateReleaseSource(old);
        Assert.Equal("github_releases", old.SourceMode);
        Assert.Equal("nubabanu/UltimateControlCenter-Public", old.GitHubRepo);
        var custom = new SelfUpdaterConfig { GitHubRepo = "example/app", SourceMode = "local_folder" };
        SentryTelemetryAndUpdaterService.MigrateReleaseSource(custom);
        Assert.Equal("example/app", custom.GitHubRepo);
        Assert.Equal("local_folder", custom.SourceMode);
    }

    [Fact]
    public void RestoreValidatesEverySelectedFileBeforeOverwritingSettings()
    {
        var dir = Directory.CreateTempSubdirectory("ucc-snapshot-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "manifest.json"),
                """{"files":["user-ui-prefs","self-updater-config"]}""");
            File.WriteAllText(Path.Combine(dir.FullName, "user-ui-prefs.cfg.json"), "{}");
            var second = Path.Combine(dir.FullName, "self-updater-config.cfg.json");
            Assert.Throws<FileNotFoundException>(() => SystemControlPlaneService.ReadSnapshot(dir.FullName, null));
            Assert.Single(SystemControlPlaneService.ReadSnapshot(dir.FullName, ["user-ui-prefs"]));
            foreach (var value in new[] { "null", "true", "[]" })
            {
                File.WriteAllText(second, value);
                Assert.Throws<InvalidDataException>(() => SystemControlPlaneService.ReadSnapshot(dir.FullName, null));
            }
            File.WriteAllText(second, "{}");
            Assert.Equal(2, SystemControlPlaneService.ReadSnapshot(dir.FullName, null).Count);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void UpdatesWaitForConsentAndNeverForceAnExit()
    {
        var parent = new DirectoryInfo(AppContext.BaseDirectory);
        while (parent != null && !File.Exists(Path.Combine(parent.FullName, "src", "Program.cs"))) parent = parent.Parent;
        Assert.NotNull(parent);
        string program = File.ReadAllText(Path.Combine(parent.FullName, "src", "Program.cs"));
        Assert.Contains("upd.ExpectedSha256, dryRunOnly: true", program);
        int recovery = program.IndexOf("MaintenanceCenter.RunRecovery(", StringComparison.Ordinal);
        int start = program.IndexOf("webApp.StartAsync()", StringComparison.Ordinal);
        Assert.True(recovery >= 0 && start > recovery);
        Assert.Contains("MaintenanceCenter.RestartRequested += form.CloseForInstaller", program);
        string swap = File.ReadAllText(Path.Combine(parent.FullName, "scripts", "Apply-UccSelfUpdate.ps1"));
        // The watchdog may terminate a failed replacement, never the active parent.
        string parentStep = swap[..swap.IndexOf("# 2. Preserve", StringComparison.Ordinal)];
        Assert.DoesNotContain("taskkill", parentStep, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Stop-Process", parentStep, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CloseMainWindow", parentStep, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WaitForExit(60000)", swap);
    }
}
