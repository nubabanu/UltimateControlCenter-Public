using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class InstalledAppBloatUninstallerTests
{
    [Theory]
    [InlineData("McAfee WebAdvisor", "McAfee, LLC", "McAfee WebAdvisor", "harmful", "critical")]
    [InlineData("McAfee LiveSafe", "McAfee, LLC", "McAfee.wps", "harmful", "warn")]
    [InlineData("Norton 360 for Gamers", "Gen Digital Inc.", "Norton360", "harmful", "warn")]
    [InlineData("Norton Game Optimizer", "NortonLifeLock", "NGO", "harmful", "critical")]
    [InlineData("RAV Endpoint Protection", "ReasonLabs", "rav", "harmful", "critical")]
    [InlineData("Wave Browser", "Wavesor Software", "WaveBrowser", "harmful", "critical")]
    [InlineData("OneLaunch", "OneLaunch Technologies", "OneLaunch_is1", "harmful", "critical")]
    [InlineData("IObit Driver Booster 12", "IObit", "Driver Booster_is1", "harmful", "critical")]
    [InlineData("Razer Cortex", "Razer Inc.", "Razer Cortex", "bloatware", "warn")]
    [InlineData("Overwolf", "Overwolf Ltd", "Overwolf", "bloatware", "warn")]
    [InlineData("Adobe Genuine Service", "Adobe Inc.", "AdobeGenuineService", "bloatware", "info")]
    [InlineData("Microsoft Clipchamp", "Microsoft", "Clipchamp.Clipchamp_4.7_x64", "bloatware", "info")]
    [InlineData("MSN News", "Microsoft", "Microsoft.BingNews_1.0_x64", "bloatware", "info")]
    [InlineData("Blender", "Blender Foundation", "Blender", "normal", "ok")]
    [InlineData("Razer Synapse", "Razer Inc.", "Razer Synapse", "normal", "ok")]
    public void EvaluateBloatSignature_ClassifiesHarmfulBloatwareAndCleanAppsAccurately(
        string displayName,
        string publisher,
        string keyName,
        string expectedCategory,
        string expectedSeverity)
    {
        var (cat, sev, _, _) = UniversalCleanupService.EvaluateBloatSignature(displayName, publisher, keyName);
        Assert.Equal(expectedCategory, cat);
        Assert.Equal(expectedSeverity, sev);
    }

    [Theory]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "{abc}", true)]
    [InlineData("Microsoft Edge WebView2 Runtime", "Microsoft Corporation", "Microsoft EdgeWebView", true)]
    [InlineData("AMD Software", "Advanced Micro Devices, Inc.", "AMD Catalyst Install Manager", true)]
    [InlineData("AMD Chipset Software", "Advanced Micro Devices, Inc.", "AMD_Chipset_IODrivers", true)]
    [InlineData("NVIDIA Graphics Driver 572.16", "NVIDIA Corporation", "{B2FE1952}", true)]
    [InlineData("Equalizer APO", "Jonas Thedering", "EqualizerAPO", true)]
    [InlineData("Nefarius HidHide", "Nefarius Software Solutions", "HidHide", true)]
    [InlineData("Razer Synapse", "Razer Inc.", "Razer Synapse", true)]
    [InlineData("Steam", "Valve Corporation", "Steam", true)]
    [InlineData("1Password CLI", "AgileBits", "1PasswordCLI", true)]
    [InlineData("KB5049981", "Microsoft Corporation", "KB5049981", true)]
    [InlineData("Razer Cortex", "Razer Inc.", "Razer Cortex", false)]
    [InlineData("McAfee LiveSafe", "McAfee", "McAfee", false)]
    [InlineData("Adobe Genuine Service", "Adobe Inc.", "AGS", false)]
    public void IsProtectedEssentialSoftware_LocksDriversRuntimesAndCoreInfrastructure(
        string displayName,
        string publisher,
        string keyName,
        bool expectedProtected)
    {
        bool actual = UniversalCleanupService.IsProtectedEssentialSoftware(displayName, publisher, keyName, "");
        Assert.Equal(expectedProtected, actual);
    }

    [Fact]
    public void DecodeRot13_DecodesWindowsUserAssistPathsLosslessly()
    {
        const string encoded = "Zvpebfbsg.JvaqbjfGrezvany_8jrxlo3q8oojr!Ncc";
        string decoded = UniversalCleanupService.DecodeRot13(encoded);
        Assert.Equal("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", decoded);
        Assert.Equal(encoded, UniversalCleanupService.DecodeRot13(decoded));
    }

    [Fact]
    public void BuildSafeWin32UninstallExecution_NormalizesMsiInstallFlagAndInnoSetup()
    {
        var (msiExe, msiQuietArgs) = UniversalCleanupService.BuildSafeWin32UninstallExecution(
            "MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}",
            "",
            preferSilent: true);
        Assert.Equal("msiexec.exe", msiExe);
        Assert.Equal("/X{12345678-1234-1234-1234-1234567890AB} /qb-! /norestart", msiQuietArgs);

        var (msiInteractiveExe, msiInteractiveArgs) = UniversalCleanupService.BuildSafeWin32UninstallExecution(
            "MsiExec.exe /I{12345678-1234-1234-1234-1234567890AB}",
            "",
            preferSilent: false);
        Assert.Equal("msiexec.exe", msiInteractiveExe);
        Assert.Equal("/X{12345678-1234-1234-1234-1234567890AB} /norestart", msiInteractiveArgs);

        string sampleInno = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SampleVendor", "unins000.exe");
        var (innoExe, innoArgs) = UniversalCleanupService.BuildSafeWin32UninstallExecution(
            $"\"{sampleInno}\"",
            "",
            preferSilent: true);
        Assert.Equal(sampleInno, innoExe);
        Assert.Contains("/SILENT", innoArgs);
        Assert.Contains("/NORESTART", innoArgs);
    }

    [Fact]
    public async Task ScanInstalledApps_AndIsolatedUninstallAndIgnore_WorkCleanlyEndToEnd()
    {
        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        string tempGt = Path.Combine(Path.GetTempPath(), $"ucc_app_uninst_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(Path.Combine(tempGt, "ControlCenter"));
            PcProfileManager.Initialize(tempGt, tempGt, Path.Combine(tempGt, "pc-profile.json"), isolatedMode: true);

            int port = Program.FindFreeLoopbackPort();
            await using var webApp = Program.BuildLocalWebServer(port, Guid.NewGuid().ToString("N"), headlessOrIsolated: true);
            var cleanup = webApp.Services.GetRequiredService<UniversalCleanupService>();

            var scan = await cleanup.ScanInstalledAppsAsync(forceRefresh: true, unusedThresholdDays: 90, includeGames: false);
            Assert.True(scan.Ok);
            Assert.Equal(90, scan.UnusedThresholdDays);
            Assert.NotNull(scan.Apps);

            // Verify zero protected drivers or VC++ runtimes leaked into uninstallable list
            Assert.DoesNotContain(scan.Apps, a => a.Name.Contains("Microsoft Visual C++", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(scan.Apps, a => a.Name.Equals("Steam", StringComparison.OrdinalIgnoreCase));

            // Verify ignore round-trip in isolated temp dir
            var ignoreRes = cleanup.SetInstalledAppIgnore("win32:hkcu:SampleTestBloat", ignored: true);
            using var igDoc = JsonDocument.Parse(JsonSerializer.Serialize(ignoreRes, UccJson.Web));
            Assert.True(igDoc.RootElement.GetProperty("ok").GetBoolean());

            // Verify isolated-mode uninstall simulation never touches real OS and returns ok=true
            var uninstRes = await cleanup.UninstallInstalledAppsAsync(new List<string> { "win32:hkcu:SampleTestBloat" }, preferSilent: true);
            using var unDoc = JsonDocument.Parse(JsonSerializer.Serialize(uninstRes, UccJson.Web));
            Assert.True(unDoc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(unDoc.RootElement.GetProperty("simulated").GetBoolean());
            Assert.Equal(1, unDoc.RootElement.GetProperty("uninstalledCount").GetInt32());
        }
        finally
        {
            PcProfileManager.Initialize(prevGt, prevWs, prevProf, isolatedMode: prevIso);
            try { if (Directory.Exists(tempGt)) Directory.Delete(tempGt, recursive: true); } catch { }
        }
    }
}
