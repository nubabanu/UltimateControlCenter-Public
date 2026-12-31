using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("PcProfileSerialTests")]
public sealed class AllPcUpdaterDevOpsAndDeprecatedCleanTests
{
    [Fact]
    public void ParseAllWingetUpgradeRows_HandlesGermanEnglishInequalityMsStoreAndRunningGuards()
    {
        const string sampleOutput = """
            Name                                       ID                                     Version         Verfügbar       Quelle
            ------------------------------------------------------------------------------------------------------------------------
            7-Zip 26.06 (x64)                          7zip.7zip                              26.06           26.07           winget
            Adobe Acrobat (64-bit)                     Adobe.Acrobat.Pro                      25.001.20474    26.003.22210    winget
            Ubisoft Connect                            Ubisoft.Connect                        < 175.4.0.13459 175.4.0.13459   winget
            Windows-Terminal                           Microsoft.WindowsTerminal              1.25.3131.0     1.25.3551.0     winget
            WhatsApp                                   9NKSQGP7F2NH                           2.2601.1.0      2.2605.2.0      msstore
            10 Aktualisierungen verfügbar.
            """;

        var compMap = new Dictionary<string, (string Id, string Category)>(StringComparer.OrdinalIgnoreCase)
        {
            ["7zip.7zip"] = ("7zip", "Core Utilities")
        };
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WindowsTerminal"
        };

        var rows = CompanionSetupService.ParseAllWingetUpgradeRows(sampleOutput, compMap, running);
        Assert.Equal(5, rows.Count);

        var sevenZip = Assert.Single(rows, r => r.PackageId == "7zip.7zip");
        Assert.True(sevenZip.IsCompanion);
        Assert.Equal("7zip", sevenZip.CompanionId);
        Assert.Equal("26.06", sevenZip.InstalledVersion);
        Assert.Equal("26.07", sevenZip.AvailableVersion);
        Assert.False(sevenZip.IsRunning);

        var ubi = Assert.Single(rows, r => r.PackageId == "Ubisoft.Connect");
        Assert.Equal("Ubisoft Connect", ubi.Name);
        Assert.Equal("< 175.4.0.13459", ubi.InstalledVersion);
        Assert.Equal("175.4.0.13459", ubi.AvailableVersion);
        Assert.Equal("Gaming & Launchers", ubi.Category);

        var wt = Assert.Single(rows, r => r.PackageId == "Microsoft.WindowsTerminal");
        Assert.True(wt.IsRunning);
        Assert.False(wt.SafeAutoDefault);

        var storePkg = Assert.Single(rows, r => r.PackageId == "9NKSQGP7F2NH");
        Assert.Equal("msstore", storePkg.Source);
        Assert.Equal("2.2605.2.0", storePkg.AvailableVersion);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("3.10.9", true)]
    [InlineData("3.12.10", true)]
    [InlineData("3.14.2", true)]
    [InlineData("3.15", false)]
    [InlineData("3.15.3", false)]
    [InlineData("3.16.0", false)]
    [InlineData("4.0.0", false)]
    public void IsPythonVenvBelowTargetMinor_AccuratelyDetectsPre315Venvs(string ver, bool expectedBelow)
    {
        Assert.Equal(expectedBelow, CompanionSetupService.IsPythonVenvBelowTargetMinor(ver, 3, 15));
    }

    [Fact]
    public void DeprecatedArtifactsCleaners_ProtectNewestDistActiveModelsAndCurrentTfm()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"ucc_depr_test_{Guid.NewGuid():N}");
        try
        {
            // 1. Dist folder: old ZIPs, old For-Player.exe, old WDSI manifests, .prev files
            string distDir = Path.Combine(tempRoot, "ControlCenter", "dist");
            Directory.CreateDirectory(distDir);

            string oldZip = Path.Combine(distDir, "UltimateControlCenter-v10.45.0-Clean-Friend-Portable.zip");
            string newZip = Path.Combine(distDir, $"UltimateControlCenter-{AppVersionInfo.DisplayVersion}-Clean-Friend-Portable.zip");
            string oldExe = Path.Combine(distDir, "UltimateControlCenter-v10.45.0-For-Player.exe");
            string newExe = Path.Combine(distDir, $"UltimateControlCenter-{AppVersionInfo.DisplayVersion}-For-Player.exe");
            string oldWdsi = Path.Combine(distDir, "WDSI-PreClearance-Manifest-v10.45.0.json");
            string newWdsi = Path.Combine(distDir, $"WDSI-PreClearance-Manifest-{AppVersionInfo.DisplayVersion}.json");
            string prevWdsi = Path.Combine(distDir, "WDSI-PreClearance-Manifest-v10.45.0.json.prev");
            string sums = Path.Combine(distDir, "SHA256SUMS.txt");

            foreach (var f in new[] { oldZip, oldExe, oldWdsi, prevWdsi, sums })
            {
                File.WriteAllText(f, "old");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-2));
            }
            foreach (var f in new[] { newZip, newExe, newWdsi })
            {
                File.WriteAllText(f, "current");
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow);
            }

            var oldDist = UniversalCleanupService.EnumerateSupersededDistFiles(distDir).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains(oldZip, oldDist);
            Assert.Contains(oldExe, oldDist);
            Assert.Contains(oldWdsi, oldDist);
            Assert.Contains(prevWdsi, oldDist);
            Assert.DoesNotContain(newZip, oldDist);
            Assert.DoesNotContain(newExe, oldDist);
            Assert.DoesNotContain(newWdsi, oldDist);
            Assert.DoesNotContain(sums, oldDist);

            // 2. LocalAI: never flag semantic-e5-small BEFORE semantic-bge-m3 is installed; DO flag once BGE-M3 is installed
            string localAi = Path.Combine(tempRoot, "LocalAI");
            string e5Dir = Path.Combine(localAi, "semantic-e5-small");
            Directory.CreateDirectory(e5Dir);
            File.WriteAllText(Path.Combine(e5Dir, "model_quantized.onnx"), "legacy");

            Assert.Empty(UniversalCleanupService.EnumerateSupersededLocalAiPaths(localAi));

            string bgeDir = Path.Combine(localAi, "semantic-bge-m3");
            Directory.CreateDirectory(bgeDir);
            File.WriteAllText(Path.Combine(bgeDir, "model_quantized.onnx"), "bge");
            File.WriteAllText(Path.Combine(bgeDir, "tokenizer.json"), "{}");

            var flaggedAi = UniversalCleanupService.EnumerateSupersededLocalAiPaths(localAi);
            Assert.Contains(e5Dir, flaggedAi);

            // 3. Stale .NET build directories: flag Debug & Release\net9.0-windows, protect Release\net11.0-windows
            string ccRoot = Path.Combine(tempRoot, "ControlCenter");
            string debugBin = Path.Combine(ccRoot, "src", "bin", "Debug");
            string oldNet9 = Path.Combine(ccRoot, "src", "bin", "Release", "net9.0-windows");
            string curNet11 = Path.Combine(ccRoot, "src", "bin", "Release", "net11.0-windows");
            Directory.CreateDirectory(debugBin);
            Directory.CreateDirectory(oldNet9);
            Directory.CreateDirectory(curNet11);

            var staleBuilds = UniversalCleanupService.EnumerateStaleDotnetBuildDirs(ccRoot, activeDotnetMajorOverride: 11);
            Assert.Contains(debugBin, staleBuilds);
            Assert.Contains(oldNet9, staleBuilds);
            Assert.DoesNotContain(curNet11, staleBuilds);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task MaintainerDevOpsService_ParsesProjectManifestsAndServesStatusCleanly()
    {
        var csproj = MaintainerDevOpsAndCloudDeployService.ParseCsprojSummary("""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0-windows</TargetFramework>
                <Version>10.48.0</Version>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="NAudio" Version="3.4.0" />
                <PackageReference Include="Microsoft.ML.OnnxRuntime" Version="1.32.0" />
              </ItemGroup>
            </Project>
            """);
        Assert.Equal("net11.0-windows", csproj.TargetFramework);
        Assert.Equal("10.48.0", csproj.Version);
        Assert.Equal("3.4.0", csproj.Packages["NAudio"]);
        Assert.Equal("1.32.0", csproj.Packages["Microsoft.ML.OnnxRuntime"]);

        var wrangler = MaintainerDevOpsAndCloudDeployService.ParseWranglerJsoncSummary("""
            {
              "name": "ucc-party-relay",
              "compatibility_date": "2026-12-30"
            }
            """);
        Assert.Equal("ucc-party-relay", wrangler.Name);
        Assert.Equal("2026-12-30", wrangler.CompatibilityDate);

        string prevGt = PcProfileManager.Current.GameToolsDir;
        string prevWs = PcProfileManager.Current.WorkspaceDir;
        string prevProf = PcProfileManager.ProfilePath;
        bool prevIso = PcProfileManager.PortableIsolatedMode;
        string tempGt = Path.Combine(Path.GetTempPath(), $"ucc_devops_iso_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(Path.Combine(tempGt, "ControlCenter"));
            PcProfileManager.Initialize(tempGt, tempGt, Path.Combine(tempGt, "pc-profile.json"), isolatedMode: true);

            int port = Program.FindFreeLoopbackPort();
            await using var webApp = Program.BuildLocalWebServer(port, Guid.NewGuid().ToString("N"), headlessOrIsolated: true);
            var devops = webApp.Services.GetRequiredService<MaintainerDevOpsAndCloudDeployService>();
            var st = JsonSerializer.SerializeToElement(await devops.GetStatusAsync(checkOutdated: false));
            Assert.True(st.GetProperty("ok").GetBoolean());
            Assert.False(st.GetProperty("isMaintainerRepo").GetBoolean());
            Assert.Equal(SentryTelemetryAndUpdaterService.GetCurrentAppVersion(), st.GetProperty("runtimeStack").GetProperty("appVersion").GetString());
        }
        finally
        {
            PcProfileManager.Initialize(prevGt, prevWs, prevProf, isolatedMode: prevIso);
            if (Directory.Exists(tempGt))
                try { Directory.Delete(tempGt, recursive: true); } catch { }
        }
    }
}
