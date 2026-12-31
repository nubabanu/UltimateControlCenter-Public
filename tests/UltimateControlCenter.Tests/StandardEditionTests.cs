using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using UltimateControlCenter;
using UltimateControlCenter.Endpoints;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public class StandardEditionTests
{
    [Fact]
    public void AutoStart_OpensWindowAndSupportsTray()
    {
        string exe = Path.Combine(Path.GetTempPath(), "UCC Test", "UltimateControlCenter.exe");
        string command = NativeAutomationWatchersService.BuildAutoStartCommand(exe);
        Assert.Equal($"\"{exe}\"", command);
        Assert.Equal($"\"{exe}\" --start-minimized", NativeAutomationWatchersService.BuildAutoStartCommand(exe,true));
    }

    [Fact]
    public void ResolveSingleInstanceNames_DefaultMode_UsesGlobalMutex()
    {
        var (mutexName, showEventName) = Program.ResolveSingleInstanceNames(isolatedTest: false, fixedPort: 0);
        Assert.Equal(@"Local\UltimateControlCenter_SingleInstance_Mutex", mutexName);
        Assert.Equal(@"Local\UltimateControlCenter_ShowWindow_Event", showEventName);
    }

    [Fact]
    public void ResolveSingleInstanceNames_IsolatedWithPort_ScopesMutexToPort()
    {
        var (mutexName, showEventName) = Program.ResolveSingleInstanceNames(isolatedTest: true, fixedPort: 5055);
        Assert.Equal(@"Local\UltimateControlCenter_Isolated_5055", mutexName);
        Assert.Equal(@"Local\UltimateControlCenter_ShowWindow_5055", showEventName);
    }

    [Fact]
    public void PcProfile_ShadowReadOnlyCatalog_PreservesVaultPathsButTrapsWriteRootsInSnapshot()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ucc-shadow-profile-test-" + Guid.NewGuid().ToString("N"));
        string fakeVault = Path.Combine(tempRoot, "ExternalVaultGames");
        string fakeFilms = Path.Combine(tempRoot, "ExternalVaultFilms");
        string fakeExternalBackup = Path.Combine(tempRoot, "LiveExternalSaveBackups");
        string snapshotDir = Path.Combine(tempRoot, "snapshot");
        Directory.CreateDirectory(snapshotDir);

        string profileJson = Path.Combine(snapshotDir, "pc-profile.json");
        var seed = new PcProfile
        {
            GameToolsDir = @"D:\GameTools",
            PrimaryGameVault = fakeVault,
            PrimaryFilmDir = fakeFilms,
            FilmRoots = new List<string> { fakeFilms },
            SeriesRoots = new List<string> { fakeFilms },
            SaveBackupRoot = fakeExternalBackup,
            SystemStateDir = Path.Combine(tempRoot, "LiveExternalSystemState"),
        };
        File.WriteAllText(profileJson, JsonSerializer.Serialize(seed));

        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        try
        {
            var profile = PcProfileManager.Initialize(
                gameToolsOverride: snapshotDir,
                workspaceOverride: snapshotDir,
                profileOverride: profileJson,
                isolatedMode: true,
                shadowReadOnlyCatalog: true);

            Assert.Equal(fakeVault, profile.PrimaryGameVault);
            Assert.Equal(fakeFilms, profile.PrimaryFilmDir);
            Assert.Equal(Path.Combine(snapshotDir, "SaveBackups"), profile.SaveBackupRoot);
            Assert.Equal(Path.Combine(snapshotDir, "SystemState"), profile.SystemStateDir);
            // Shadow catalog must NOT create directories on non-existent external vault paths
            Assert.False(Directory.Exists(fakeVault));
            Assert.False(Directory.Exists(fakeExternalBackup));
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                PcProfileManager.Initialize(prevGt, prevWs, null, prevIso);
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LiveBist_OnCodeLevelProbeFailed_OnlyFiresForCodeLevelAllowlist()
    {
        var fired = new List<string>();
        void Handler(BistProbeResult r) => fired.Add(r.Id);
        LiveSubsystemBistService.OnCodeLevelProbeFailed += Handler;
        try
        {
            var probes = new List<BistProbeResult>
            {
                new() { Id = "global_hotkeys_and_media", Status = "fail", Error = "Hotkey taken" },
                new() { Id = "display_topology_and_hdr", Status = "fail", Error = "Unplugged TV" },
                new() { Id = "gog_emu_and_companions", Status = "fail", Error = "Optional DLL missing" },
                new() { Id = "internal_api_contract_sweep", Status = "fail", Error = "HTTP 500 on /api/games" },
                new() { Id = "json_config_and_storage_integrity", Status = "fail", Error = "Corrupt JSON" },
                new() { Id = "internal_api_contract_sweep", Status = "pass", Detail = "All ok" },
            };
            LiveSubsystemBistService.NotifyCodeLevelFailuresForTest(probes);
        }
        finally
        {
            LiveSubsystemBistService.OnCodeLevelProbeFailed -= Handler;
        }

        Assert.Equal(new[] { "internal_api_contract_sweep", "json_config_and_storage_integrity" }, fired);
    }

    [Fact]
    public void Standard_ExportsOwnFilesEvenWhenNextToADeveloperInstallation()
    {
        var root = Directory.CreateTempSubdirectory("ucc-sibling-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "app"));
            Assert.Equal(AppContext.BaseDirectory.TrimEnd('\\', '/'),
                UserCustomizationAndRulesService.ResolveFriendPackageSource(root.FullName));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("GET", "/api/dev-studio/context")]
    [InlineData("GET", "/api/devops/job/status")]
    [InlineData("POST", "/api/devops/job/start")]
    public async Task ReleaseBuild_DoesNotExposeDeveloperRoutes(string method, string route)
    {
        int port = Program.FindFreeLoopbackPort();
        const string tok = "rel-session-token";
        var app = Program.BuildLocalWebServer(port, tok, headlessOrIsolated: true);
        await app.StartAsync();
        try
        {
            using var http = new HttpClient();
            using var req = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{route}");
            req.Headers.Add("X-UCC-Token", tok);
            using var resp = await http.SendAsync(req);
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void ReleaseBuild_ExcludesDevStudioTypesAndKeepsUpdaterEnabled()
    {
        var asm = typeof(Program).Assembly;
        Assert.Null(asm.GetType("UltimateControlCenter.Endpoints.DevStudioBridgeEndpoints"));
        Assert.Null(typeof(MaintainerDevOpsAndCloudDeployService).GetMethod("StartMaintainerJob"));
        Assert.Null(typeof(MaintainerDevOpsAndCloudDeployService).GetMethod("ResolveMaintainerRepoRoot"));

        string tempGt = Path.Combine(Path.GetTempPath(), "ucc-rel-upd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempGt);
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        try
        {
            PcProfileManager.Initialize(tempGt, tempGt, null, isolatedMode: true);
            var svc = new SentryTelemetryAndUpdaterService(new ProcessRunner());
            Assert.True(svc.ShouldAutoCheckOnStartup());
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(prevGt))
                PcProfileManager.Initialize(prevGt, prevWs, null, prevIso);
            try { Directory.Delete(tempGt, recursive: true); } catch { }
        }
    }

}
