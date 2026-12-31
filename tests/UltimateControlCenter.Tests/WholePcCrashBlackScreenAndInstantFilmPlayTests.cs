using System.Text;
using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class WholePcCrashBlackScreenAndInstantFilmPlayTests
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
        throw new DirectoryNotFoundException("Could not locate UltimateControlCenter repository root.");
    }

    [Fact]
    public void ParseUnrealCrashContextXml_DecodesDx12DeviceRemoved_MemoryStarvation_Rdna2Hags_AndUnsafeConfig_AndStabilizerHealsInis()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ucc_ue_crash_{Guid.NewGuid():N}");
        try
        {
            string gameRoot = Path.Combine(tempRoot, "Lies of P");
            string subProj = Path.Combine(gameRoot, "LiesofP");
            string binDir = Path.Combine(subProj, "Binaries", "Win64");
            string cfgDir = Path.Combine(subProj, "Saved", "Config", "WindowsNoEditor");
            string crashDir = Path.Combine(subProj, "Saved", "Crashes", "UE4CC-Windows-AF46E98B41B834FED8130ABC994F892D_0000");

            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(crashDir);

            string shipExe = Path.Combine(binDir, "LOP-Win64-Shipping.exe");
            File.WriteAllBytes(shipExe, Encoding.ASCII.GetBytes("MZ-SYNTHETIC-LOP"));

            string gusPath = Path.Combine(cfgDir, "GameUserSettings.ini");
            File.WriteAllText(gusPath, string.Join("\r\n", new[]
            {
                "[/Script/ProjectP.LGameUserSettings]",
                "ResolutionSizeX=3840",
                "ResolutionSizeY=2160",
                "FullscreenMode=0",
                "LastConfirmedFullscreenMode=0",
                "PreferredFullscreenMode=0",
                "FrameRateLimit=0.000000",
                "bUseHDRDisplayOutput=True"
            }), new UTF8Encoding(false));

            string engPath = Path.Combine(cfgDir, "Engine.ini");
            File.WriteAllText(engPath, string.Join("\r\n", new[]
            {
                "[SystemSettings]",
                "r.Streaming.PoolSize=8192",
                "r.Streaming.LimitPoolSizeToVRAM=1"
            }), new UTF8Encoding(false));

            string xmlPath = Path.Combine(crashDir, "CrashContext.runtime-xml");
            string xmlContent = $"""
<?xml version="1.0" encoding="UTF-8"?>
<FGenericCrashContext>
  <RuntimeProperties>
    <CrashVersion>3</CrashVersion>
    <CrashGUID>UE4CC-Windows-AF46E98B41B834FED8130ABC994F892D_0000</CrashGUID>
    <CrashType>GPUCrash</CrashType>
    <GameName>UE4-LiesofP</GameName>
    <ExecutableName>LOP-Win64-Shipping</ExecutableName>
    <SecondsSinceStart>0</SecondsSinceStart>
    <BaseDir>{binDir}</BaseDir>
    <RootDir>{gameRoot}</RootDir>
    <ErrorMessage>LowLevelFatalError [File:D3D12Allocation.cpp] [Line: 1381] Adapter-&gt;CreateCommittedResource(Desc, GetGPUMask(), HeapProps, InitialState, ClearValue, &amp;NewResource, Name, false) failed at D3D12Allocation.cpp:1381 with error DXGI_ERROR_DEVICE_REMOVED</ErrorMessage>
    <MemoryStats.TotalPhysical>34272546816</MemoryStats.TotalPhysical>
    <MemoryStats.AvailablePhysical>1060290560</MemoryStats.AvailablePhysical>
    <MemoryStats.AvailableVirtual>5211377664</MemoryStats.AvailableVirtual>
  </RuntimeProperties>
  <EngineData>
    <RHI.RHIName>D3D12</RHI.RHIName>
    <RHI.AdapterName>AMD Radeon RX 6950 XT</RHI.AdapterName>
  </EngineData>
</FGenericCrashContext>
""";
            File.WriteAllText(xmlPath, xmlContent, new UTF8Encoding(false));

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dto = SystemCrashAndSelfDoctorService.ParseUnrealCrashContextXml(
                new FileInfo(xmlPath),
                ackMap: null,
                gpuName: "AMD Radeon RX 6950 XT",
                isRdna12: true,
                hagsOn: true,
                mpoDisabled: false,
                tdrDelay: 2,
                seenGuids: seen);

            Assert.NotNull(dto);
            Assert.Equal("GPUCrash (D3D12)", dto!.Kind);
            Assert.Equal("DXGI_ERROR_DEVICE_REMOVED", dto.ExceptionCode);
            Assert.Equal("stabilize_ue_dx12_game", dto.FixAction);
            Assert.Contains("Lies of P", dto.ExeName, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CreateCommittedResource", dto.RootCause, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("1,011", dto.RootCause.Replace('.', ','), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("HAGS", dto.RootCause, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("FullscreenMode=0", dto.RootCause, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("FrameRateLimit=0", dto.RootCause, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("8192", dto.RootCause, StringComparison.OrdinalIgnoreCase);

            // Deduplication check: second pass with same GUID returns null
            var dup = SystemCrashAndSelfDoctorService.ParseUnrealCrashContextXml(
                new FileInfo(xmlPath), null, "AMD Radeon RX 6950 XT", true, true, false, 2, seen);
            Assert.Null(dup);

            // Now run StabilizeUnrealDx12GameFilesCore (sandboxed: includeLocalAppData = false)
            var changes = SystemCrashAndSelfDoctorService.StabilizeUnrealDx12GameFilesCore(
                title: "Lies of P",
                gameRoot: gameRoot,
                configDir: cfgDir,
                includeLocalAppData: false);

            Assert.NotEmpty(changes);
            Assert.True(File.Exists(gusPath + ".ucc_crash_fix_bak"), "Expected .ucc_crash_fix_bak backup for GameUserSettings.ini");
            Assert.True(File.Exists(engPath + ".ucc_crash_fix_bak"), "Expected .ucc_crash_fix_bak backup for Engine.ini");

            string healedGus = File.ReadAllText(gusPath);
            Assert.Contains("FullscreenMode=1", healedGus, StringComparison.Ordinal);
            Assert.Contains("LastConfirmedFullscreenMode=1", healedGus, StringComparison.Ordinal);
            Assert.Contains("PreferredFullscreenMode=1", healedGus, StringComparison.Ordinal);
            Assert.DoesNotContain("FrameRateLimit=0.000000", healedGus, StringComparison.Ordinal);

            string healedEng = File.ReadAllText(engPath);
            Assert.Contains("r.Streaming.PoolSize=4096", healedEng, StringComparison.Ordinal);

            string dx11Fallback = Path.Combine(gameRoot, "Launch-Safe-DX11.cmd");
            Assert.True(File.Exists(dx11Fallback), "Expected Launch-Safe-DX11.cmd fallback script");
            Assert.Contains("-dx11", File.ReadAllText(dx11Fallback), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task WorkbenchBlackScreenWizard_AndInstantFilmPlayWiring_AreFullyConnectedAndLocalized()
    {
        string repoRoot = ResolveRepoRoot();

        // 1. Verify Instant Film Play non-blocking mpv IPC hot-attach + native MPC-VR registry writer + single-hop filmId auto-tune
        string cinemaCs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "src", "Services", "CinemaAndSystemService.cs"));
        Assert.Contains("FetchAndHotAttachSubtitlesToRunningMpvAsync", cinemaCs, StringComparison.Ordinal);
        Assert.Contains("--gpu-shader-cache-dir=", cinemaCs, StringComparison.Ordinal);
        string preferences = await File.ReadAllTextAsync(Path.Combine(repoRoot, "src", "Services", "CinemaPreferences.cs"));
        Assert.Contains("PrepareCinemaChanges", preferences, StringComparison.Ordinal);
        Assert.Contains("MpcRenderer", preferences, StringComparison.Ordinal);
        Assert.Contains("key.SetValue(value.Key", preferences, StringComparison.Ordinal);
        Assert.DoesNotContain("Set-CinemaAudioMode.ps1", preferences, StringComparison.Ordinal);
        Assert.DoesNotContain("mpv.conf", preferences, StringComparison.Ordinal);

        string intelEndpointsCs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "src", "Endpoints", "IntelligenceAndAutoTuneEndpoints.cs"));
        Assert.Contains("body.FilmId", intelEndpointsCs, StringComparison.Ordinal);
        Assert.Contains("GetOptimalFilmRecipe", intelEndpointsCs, StringComparison.Ordinal);

        string appStoreJs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "stores", "appStore.js"));
        var play = appStoreJs[appStoreJs.IndexOf("export async function quickAutoTuneAndLaunch", StringComparison.Ordinal)..];
        play = play[..play.IndexOf("export async function runAskGameCheck", StringComparison.Ordinal)];
        Assert.Contains("/api/library/play", play, StringComparison.Ordinal);
        Assert.Contains("id: String(item.id)", play, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/autotune/", play, StringComparison.Ordinal);
        var library = await File.ReadAllTextAsync(Path.Combine(repoRoot, "src", "Endpoints", "LibraryAndModsEndpoints.cs"));
        Assert.Contains("cinema.PlayFilmAsync(film.FilePath",library,StringComparison.Ordinal);

        // 2. Verify Workbench UI exposes 11 Wizards including black_screen + full TR & DE localization
        string wbVue = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "components", "TroubleshootingWorkbenchPanel.vue"));
        Assert.Contains("id: 'black_screen'", wbVue, StringComparison.Ordinal);
        Assert.Contains("Screen Goes Black / Flickers / Display Drops", wbVue, StringComparison.Ordinal);
        Assert.Contains("Fix My Problem (11 Wizards)", wbVue, StringComparison.Ordinal);

        string trJs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogTr.js"));
        string deJs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogDe.js"));
        Assert.Contains("Screen Goes Black / Flickers / Display Drops", trJs, StringComparison.Ordinal);
        Assert.Contains("Screen Goes Black / Flickers / Display Drops", deJs, StringComparison.Ordinal);
        Assert.Contains("1-Click Apply Universal Black-Screen & Display-Drop Shield (UAC)", trJs, StringComparison.Ordinal);
        Assert.Contains("1-Click Apply Universal Black-Screen & Display-Drop Shield (UAC)", deJs, StringComparison.Ordinal);

        // 3. Execute live SelfTroubleshootingWorkbenchService "black_screen" wizard in isolated sandbox mode
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        string tempGt = Path.Combine(Path.GetTempPath(), $"ucc_wb_bs_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(Path.Combine(tempGt, "ControlCenter"));
            PcProfileManager.Initialize(tempGt, tempGt, Path.Combine(tempGt, "pc-profile.json"), isolatedMode: true);

            int port = Program.FindFreeLoopbackPort();
            await using var webApp = Program.BuildLocalWebServer(port, Guid.NewGuid().ToString("N"), headlessOrIsolated: true);
            var wb = (SelfTroubleshootingWorkbenchService)webApp.Services.GetService(typeof(SelfTroubleshootingWorkbenchService))!;
            Assert.NotNull(wb);

            var wizObj = await wb.RunSymptomWizardAsync("black_screen");
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(wizObj, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var root = doc.RootElement;
            Assert.Equal(root.GetProperty("failCount").GetInt32() == 0, root.GetProperty("ok").GetBoolean());
            Assert.Equal("black_screen", root.GetProperty("symptomId").GetString());

            var stepIds = root.GetProperty("steps").EnumerateArray()
                .Select(s => s.GetProperty("id").GetString() ?? "")
                .ToList();
            Assert.Contains("wiz_mpo_tdr", stepIds);
            Assert.Contains("wiz_hags", stepIds);
            Assert.Contains("wiz_dwm_commit", stepIds);
            Assert.Contains("wiz_kp41", stepIds);
            Assert.Contains("wiz_psu_guard", stepIds);
        }
        finally
        {
            PcProfileManager.Initialize(prevGt, prevWs, prevProf, isolatedMode: prevIso);
            try { if (Directory.Exists(tempGt)) Directory.Delete(tempGt, recursive: true); } catch { }
        }
    }
}
