using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class HomeCommandDeckTests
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
    public async Task BuildHomeCommandDeckSnapshot_ExposesSixHardwareAndPeripheralStatePillars_Problems_AndOptimizations()
    {
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        string tempGt = Path.Combine(Path.GetTempPath(), $"ucc_home_deck_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(Path.Combine(tempGt, "ControlCenter"));
            PcProfileManager.Initialize(tempGt, tempGt, Path.Combine(tempGt, "pc-profile.json"), isolatedMode: true);

            int port = Program.FindFreeLoopbackPort();
            await using var webApp = Program.BuildLocalWebServer(port, Guid.NewGuid().ToString("N"), headlessOrIsolated: true);

            var wb = webApp.Services.GetRequiredService<SelfTroubleshootingWorkbenchService>();
            var perf = webApp.Services.GetRequiredService<PerformanceDriversService>();
            var setup = webApp.Services.GetRequiredService<CompanionSetupService>();
            var games = webApp.Services.GetRequiredService<GamesCoopAndOverlaysService>();
            var musicDl = webApp.Services.GetRequiredService<CollectionsAndMusicDlService>();
            var input = webApp.Services.GetRequiredService<InputTuningService>();

            var snapObj = await wb.BuildHomeCommandDeckSnapshotAsync(perf, setup, games, musicDl, input, forceRefresh: true);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(snapObj, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var root = doc.RootElement;

            Assert.True(root.GetProperty("ok").GetBoolean());
            int score = root.GetProperty("readinessScore").GetInt32();
            Assert.InRange(score, 10, 100);
            Assert.Equal(6, root.GetProperty("totalPillarsCount").GetInt32());

            var pillarIds = root.GetProperty("statePillars")
                .EnumerateArray()
                .Select(p => p.GetProperty("id").GetString() ?? "")
                .ToList();

            Assert.Equal(
                new[]
                {
                    "cpu_ram_storage",
                    "gpu_display_hdr",
                    "audio_mic_discord",
                    "mouse_keyboard_hotkeys",
                    "controllers_wheels_rgb",
                    "engine_rtss_companions"
                },
                pillarIds);

            Assert.Equal(JsonValueKind.Array, root.GetProperty("problemsToFix").ValueKind);
            Assert.Equal(JsonValueKind.Array, root.GetProperty("thingsToDo").ValueKind);

            int missingPts = root.GetProperty("missingPoints").GetInt32();
            Assert.Equal(100 - score, missingPts);

            int sumImpacts = 0;
            foreach (var pEl in root.GetProperty("problemsToFix").EnumerateArray())
            {
                if (pEl.TryGetProperty("pointImpact", out var pi))
                    sumImpacts += pi.GetInt32();
            }
            foreach (var tEl in root.GetProperty("thingsToDo").EnumerateArray())
            {
                if (tEl.TryGetProperty("pointImpact", out var ti))
                    sumImpacts += ti.GetInt32();
            }
            if (missingPts > 0 && (root.GetProperty("problemsCount").GetInt32() + root.GetProperty("optimizationsCount").GetInt32()) > 0)
            {
                Assert.Equal(missingPts, sumImpacts);
                Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("scoreBreakdown").GetString()));
            }

            // Verify Wave 7 path_doctor_only fast mode skips heavy localAiHub scan
            var w7Svc = webApp.Services.GetRequiredService<Wave7PortabilityAndSelfHealingService>();
            var fastW7 = await w7Svc.GetFullStatusAsync("path_doctor_only", forceRefresh: true);
            using var w7Doc = JsonDocument.Parse(JsonSerializer.Serialize(fastW7, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Assert.True(w7Doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("path_doctor_only", w7Doc.RootElement.GetProperty("mode").GetString());
            Assert.False(w7Doc.RootElement.TryGetProperty("localAiHub", out _));
            Assert.True(w7Doc.RootElement.TryGetProperty("storageAndVolumes", out _));
        }
        finally
        {
            PcProfileManager.Initialize(prevGt, prevWs, prevProf, isolatedMode: prevIso);
            try { if (Directory.Exists(tempGt)) Directory.Delete(tempGt, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task HomeCommandDeckPanel_IsMountedOnHomeAndScenes_HasSemanticButtonHues_AndFullTrDeTranslations()
    {
        string repoRoot = ResolveRepoRoot();

        string occVue = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "views", "OccasionsDeckView.vue"));
        Assert.Contains("HomeCommandDeckPanel", occVue, StringComparison.Ordinal);
        Assert.Contains("<HomeCommandDeckPanel />", occVue, StringComparison.Ordinal);

        string deckVue = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "components", "HomeCommandDeckPanel.vue"));
        Assert.Contains("/api/overview/command-deck", deckVue, StringComparison.Ordinal);
        Assert.Contains("/api/overview/command-deck/action", deckVue, StringComparison.Ordinal);
        Assert.Contains("make_rig_ready_safe", deckVue, StringComparison.Ordinal);
        Assert.Contains("unlock_all_uac_hardware", deckVue, StringComparison.Ordinal);

        // Verify every <button> in HomeCommandDeckPanel carries a semantic hue or :class binding
        var btnTags = Regex.Matches(deckVue, @"<button\b(?:""[^""]*""|'[^']*'|[^>""'])*>", RegexOptions.Singleline);
        Assert.NotEmpty(btnTags);
        var hueRx = new Regex(@"\bbtn-(emerald|cyan|teal|purple|indigo|amber|gold|copper|rose|pink|lime)\b|:class=");
        foreach (Match m in btnTags)
        {
            Assert.Matches(hueRx, m.Value);
        }

        string trJs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogTr.js"));
        string deJs = await File.ReadAllTextAsync(Path.Combine(repoRoot, "ui-src", "src", "locales", "i18nCatalogDe.js"));
        foreach (string requiredKey in new[]
        {
            "Rig, Hardware & Peripherals Command Deck",
            "CPU, RAM & NVMe Storage",
            "GPU, Display, HDR & Shield",
            "Headset, EQ APO & Microphone",
            "Mouse, Keyboard & Hotkeys",
            "Controllers, Sim-Rig, USB & RGB",
            "Engine Health, RTSS & PC Kit",
            "1-Click Hardware, USB & Black-Screen Shield (UAC)",
            "100% Ready to Go"
        })
        {
            Assert.Contains(requiredKey, trJs, StringComparison.Ordinal);
            Assert.Contains(requiredKey, deJs, StringComparison.Ordinal);
        }

        // Verify RDNA 2 vs RTX 5090 HAGS hardware readiness logic
        var rdna2Bp = UniversalPlatformResolver.BuildHardwareOptimalRigBlueprint("AMD Ryzen 5 7600X", "AMD Radeon RX 6950 XT");
        var rdna2ForcedOnAudit = PerformanceDriversService.BuildLiveOptimizationReadinessAudit(
            rdna2Bp, "e9a42b02-d5df-448d-aa00-03f14749eb61", "Ultimate Performance", true, true, hagsValue: 2, 0, true, true, false);
        using var rDoc = JsonDocument.Parse(JsonSerializer.Serialize(rdna2ForcedOnAudit));
        var rGpuChk = rDoc.RootElement.GetProperty("hardwareAdminUnlock").GetProperty("checks")
            .EnumerateArray().Single(c => c.GetProperty("id").GetString() == "gpu_driver_unlock");
        Assert.False(rGpuChk.GetProperty("active").GetBoolean());
        Assert.Contains("RDNA2 Safe HAGS=OFF", rGpuChk.GetProperty("target").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void StateAwarePostRepairGuards_FilterBenignSocketCancellations_AndAutoSupersedeStabilizedUe4Crashes()
    {
        // 1. Benign cancellation & OperationAborted sockets must never pollute Runtime Fault Bus
        Assert.True(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(new OperationCanceledException()));
        Assert.True(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(new TaskCanceledException()));
        Assert.True(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(new ObjectDisposedException("socket")));
        Assert.True(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(
            new IOException("wrapped", new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.OperationAborted))));

        // Real operational failures must STILL be recorded
        Assert.False(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(new InvalidOperationException("Real fault")));
        Assert.False(SubsystemFaultBus.IsBenignCancellationOrAbortedSocket(
            new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused)));

        // 2. Once GameUserSettings.ini is stabilized after a crash timestamp, older UE4 CrashContext dumps flip to SupersededByNewerBuild = true
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ucc_postrepair_{Guid.NewGuid():N}");
        try
        {
            string subProj = Path.Combine(tempRoot, "LiesofP");
            string cfgDir = Path.Combine(subProj, "Saved", "Config", "WindowsNoEditor");
            string crashDir = Path.Combine(subProj, "Saved", "Crashes", "UE4CC-Windows-OLD_0000");
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(crashDir);

            string xmlPath = Path.Combine(crashDir, "CrashContext.runtime-xml");
            File.WriteAllText(xmlPath, """
<?xml version="1.0" encoding="UTF-8"?>
<FGenericCrashContext>
  <RuntimeProperties>
    <CrashGUID>UE4CC-Windows-OLD_0000</CrashGUID>
    <CrashType>GPUCrash</CrashType>
    <GameName>UE4-LiesofP</GameName>
    <ExecutableName>LOP-Win64-Shipping</ExecutableName>
    <SecondsSinceStart>0</SecondsSinceStart>
    <ErrorMessage>DXGI_ERROR_DEVICE_REMOVED</ErrorMessage>
  </RuntimeProperties>
  <EngineData>
    <RHI.RHIName>D3D12</RHI.RHIName>
    <RHI.AdapterName>AMD Radeon RX 6950 XT</RHI.AdapterName>
  </EngineData>
</FGenericCrashContext>
""");
            File.SetLastWriteTimeUtc(xmlPath, DateTime.UtcNow.AddHours(-3));

            string gusPath = Path.Combine(cfgDir, "GameUserSettings.ini");
            File.WriteAllText(gusPath, "FullscreenMode=1\r\nFrameRateLimit=230.000000\r\n");
            File.SetLastWriteTimeUtc(gusPath, DateTime.UtcNow);

            string engPath = Path.Combine(cfgDir, "Engine.ini");
            File.WriteAllText(engPath, "[SystemSettings]\r\nr.Streaming.PoolSize=4096\r\n");

            var parsed = SystemCrashAndSelfDoctorService.ParseUnrealCrashContextXml(
                new FileInfo(xmlPath), null, "AMD Radeon RX 6950 XT", true, false, true, 10);
            Assert.NotNull(parsed);
            Assert.True(parsed!.SupersededByNewerBuild);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DiscordLevelDbWalWriter_AndMediaEngineBypassPatcher_RoundTripCleanly_ToCustomApoCompatibleState()
    {
        string tempLdb = Path.Combine(Path.GetTempPath(), $"ucc_discord_ldb_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempLdb);
            string logPath = Path.Combine(tempLdb, "015761.log");
            byte[] keyBytes = System.Text.Encoding.ASCII.GetBytes("_https://discord.com\x00\x01MediaEngineStore");

            string studioJson = """{"default":{"mode":"VOICE_ACTIVITY","inputDeviceId":"default","inputVolume":100,"automaticAudioSubsystem":true,"bypassSystemInputProcessing":true,"activeInputProfile":"STUDIO","noiseCancellation":true}}""";
            byte[] studioBody = System.Text.Encoding.UTF8.GetBytes(studioJson);
            byte[] studioRawVal = new byte[1 + studioBody.Length];
            studioRawVal[0] = 0x01; // Chromium UTF-8 value prefix
            Buffer.BlockCopy(studioBody, 0, studioRawVal, 1, studioBody.Length);

            using (var fs = new FileStream(logPath, FileMode.Create, FileAccess.ReadWrite))
            {
                byte[] b1 = AudioAndMicService.BuildLevelDbWalWriteBatchPayload(140572UL, keyBytes, studioRawVal);
                AudioAndMicService.AppendLevelDbWalRecord(fs, b1);
            }

            // 1. Read back initial STUDIO + bypassSystemInputProcessing=true record
            var initial = AudioAndMicService.TryReadLatestDiscordMediaEngineRecord(tempLdb);
            Assert.True(initial.Found);
            Assert.Equal(140572UL, initial.RecordSeq);
            var snapBefore = AudioAndMicService.ParseDiscordMediaEngineSnapshot(initial.ExtractedJson);
            Assert.True(snapBefore.Parsed);
            Assert.Equal("STUDIO", snapBefore.ActiveInputProfile);
            Assert.True(snapBefore.BypassSystemInputProcessing);

            var healthBefore = AudioAndMicService.EvaluateDiscordVoiceHealth(
                installed: true, isRunning: true, clientName: "Discord", settingsPath: Path.Combine(tempLdb, "settings.json"),
                audioSubsystem: "experimental", media: snapBefore, eqApoHookedCapture: true, rnnoiseEnabled: false, activeCaptureIds: null);
            Assert.Equal("warn", healthBefore.Status);
            Assert.Equal("fix_discord_voice_eq_bypass", healthBefore.PrimaryFixAction);

            // 2. Patch JSON & append higher-sequence WAL record (simulating 1-Click Enable Equalizer APO in Discord)
            var (patchOk, prevProf, updatedJson, err) = AudioAndMicService.PatchDiscordMediaEngineBypassJson(initial.ExtractedJson);
            Assert.True(patchOk, err);
            Assert.Equal("STUDIO", prevProf);

            byte[] updatedBody = System.Text.Encoding.UTF8.GetBytes(updatedJson);
            byte[] updatedRawVal = new byte[1 + updatedBody.Length];
            updatedRawVal[0] = initial.RawValue[0];
            Buffer.BlockCopy(updatedBody, 0, updatedRawVal, 1, updatedBody.Length);

            using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.ReadWrite))
            {
                byte[] b2 = AudioAndMicService.BuildLevelDbWalWriteBatchPayload(initial.GlobalMaxSeq + 16UL, initial.RawKey, updatedRawVal);
                AudioAndMicService.AppendLevelDbWalRecord(fs, b2);
            }

            // 3. Verify sequence-ordered reader picks the new CUSTOM + bypassSystemInputProcessing=false record
            var after = AudioAndMicService.TryReadLatestDiscordMediaEngineRecord(tempLdb);
            Assert.True(after.Found);
            Assert.True(after.RecordSeq > initial.RecordSeq);
            var snapAfter = AudioAndMicService.ParseDiscordMediaEngineSnapshot(after.ExtractedJson);
            Assert.True(snapAfter.Parsed);
            Assert.Equal("CUSTOM", snapAfter.ActiveInputProfile);
            Assert.False(snapAfter.BypassSystemInputProcessing);

            var healthAfter = AudioAndMicService.EvaluateDiscordVoiceHealth(
                installed: true, isRunning: true, clientName: "Discord", settingsPath: Path.Combine(tempLdb, "settings.json"),
                audioSubsystem: "experimental", media: snapAfter, eqApoHookedCapture: true, rnnoiseEnabled: false, activeCaptureIds: null);
            Assert.Equal("pass", healthAfter.Status);
            Assert.Empty(healthAfter.Issues);
        }
        finally
        {
            try { if (Directory.Exists(tempLdb)) Directory.Delete(tempLdb, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SageAndClassicDx9CrashClassifier_DistinguishesMsvcr71AccessViolation_FromMissingVcRedist_AndStabilizesOptionsIni()
    {
        // 1. BFME / RotWK game.dat 0xC0000005 in MSVCR71.dll must classify as stabilize_classic_dx9_game (NOT install_vcredist)
        string fakeGameDir = Path.Combine(Path.GetTempPath(), $"ucc_bfme25_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(fakeGameDir);
            string fakeExe = Path.Combine(fakeGameDir, "game.dat");
            string fakeMsvcr = Path.Combine(fakeGameDir, "MSVCR71.dll");
            File.WriteAllText(Path.Combine(fakeGameDir, "ini.big"), "BIG4");

            var sageCrash = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
                "game.dat", fakeExe, "MSVCR71.dll", fakeMsvcr, "0xC0000005", "game");
            Assert.Equal("stabilize_classic_dx9_game", sageCrash.FixAction);
            Assert.Contains("SAGE Engine", sageCrash.Cause, StringComparison.Ordinal);

            // 2. Truly missing DLL (0xC0000135 in vcruntime140.dll) must still classify as install_vcredist
            var missingVc = SystemCrashAndSelfDoctorService.ClassifyApplicationCrash(
                "ModernGame.exe", Path.Combine(fakeGameDir, "ModernGame.exe"), "vcruntime140.dll", "", "0xC0000135", "game");
            Assert.Equal("install_vcredist", missingVc.FixAction);

            // 3. StabilizeSageOptionsIniDirectories syncs native 4K resolution, disables EAX3, and writes .ucc.bak
            string optDir = Path.Combine(fakeGameDir, "My Rise of the Witch-king Files");
            Directory.CreateDirectory(optDir);
            string optFile = Path.Combine(optDir, "Options.ini");
            File.WriteAllText(optFile, "AmbientVolume = 28\r\nResolution = 1920 1080\r\nTimesInGame = 558\r\nUseEAX3 = yes\r\n");

            var changes = SystemCrashAndSelfDoctorService.StabilizeSageOptionsIniDirectories(new[] { optDir }, 3840, 2160);
            Assert.NotEmpty(changes);
            Assert.True(File.Exists(optFile + ".ucc.bak"));

            string updatedIni = File.ReadAllText(optFile);
            Assert.Contains("Resolution = 3840 2160", updatedIni, StringComparison.Ordinal);
            Assert.Contains("TimesInGame = 558", updatedIni, StringComparison.Ordinal);
            Assert.Contains("UseEAX3 = no", updatedIni, StringComparison.Ordinal);
            Assert.Contains("IdealStaticGameLOD = High", updatedIni, StringComparison.Ordinal);

            // 4. Verify SelfDoctorPanel & SelfTroubleshootingWorkbenchService never silently batch-downclock 347W Tuned GPU to Quiet
            string repoRoot = ResolveRepoRoot();
            string docVue = File.ReadAllText(Path.Combine(repoRoot, "ui-src", "src", "components", "SelfDoctorPanel.vue"));
            Assert.Contains("f.fixAction !== 'gpu_safe_quiet'", docVue, StringComparison.Ordinal);

            string wbCs = File.ReadAllText(Path.Combine(repoRoot, "src", "Services", "SelfTroubleshootingWorkbenchService.cs"));
            Assert.Contains("or \"gpu_safe_quiet\"", wbCs, StringComparison.Ordinal);
        }
        finally
        {
            try { if (Directory.Exists(fakeGameDir)) Directory.Delete(fakeGameDir, recursive: true); } catch { }
        }
    }
}
