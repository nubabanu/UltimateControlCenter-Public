using System.Text.Json;
using Microsoft.Win32;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("StaticChangeLedger")]
public sealed class PcPilotPowerToolsTests
{
    [Fact]
    public void ValidateRecyclePath_BlocksWindowsSystemDirAndSecretVaults()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var r1 = PcPilotPowerTools.ValidateRecyclePath(Path.Combine(winDir, "notepad.exe"));
        Assert.False(r1.Safe);

        string sshKey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "id_ed25519");
        var r2 = PcPilotPowerTools.ValidateRecyclePath(sshKey);
        Assert.False(r2.Safe);
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows", false)]
    [InlineData(@"HKEY_LOCAL_MACHINE\SYSTEM", false)]
    [InlineData(@"HKCU\Software\UltimateControlCenter\PilotTest", true)]
    [InlineData(@"Software\UltimateControlCenter\PilotTest", true)]
    public void ValidateHkcuPath_AllowsOnlyHkcuAndRejectsHklm(string raw, bool expectedSafe)
    {
        var (safe, _, _) = PcPilotPowerTools.ValidateHkcuPath(raw);
        Assert.Equal(expectedSafe, safe);
    }

    [Fact]
    public async Task ExecutePowerToolAsync_RegistrySetHkcu_WritesValueAndRestoresCleanly()
    {
        string testSubKey = $@"Software\UltimateControlCenter\PilotUnitTest_{Guid.NewGuid():N}";
        var tools = new PcPilotPowerTools(new ProcessRunner());
        var cfg = new PcPilotConfig { AllowAutoRegistryWrite = true };
        var args = new Dictionary<string, JsonElement>
        {
            ["path"] = JsonSerializer.SerializeToElement($@"HKCU\{testSubKey}"),
            ["name"] = JsonSerializer.SerializeToElement("TestVal"),
            ["value"] = JsonSerializer.SerializeToElement("ok_42"),
            ["valueKind"] = JsonSerializer.SerializeToElement("String")
        };

        try
        {
            var (ok, msg) = await tools.ExecutePowerToolAsync("pilot_registry_set_hkcu", args, cfg, CancellationToken.None);
            Assert.True(ok, msg);
            using var k = Registry.CurrentUser.OpenSubKey(testSubKey);
            Assert.Equal("ok_42", k?.GetValue("TestVal")?.ToString());
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false); } catch { }
            UnifiedChangeLedger.ClearAllForTest();
        }
    }

    [Fact]
    public async Task ExecutePowerToolAsync_PowerShell_BlocksDestructiveCommandsAndElevatedWhenDisabled()
    {
        var tools = new PcPilotPowerTools(new ProcessRunner());
        var cfg = new PcPilotConfig { AllowAutoPowerShell = true, AllowElevatedRunAsPowerShell = false };

        var destructive = new Dictionary<string, JsonElement>
        {
            ["command"] = JsonSerializer.SerializeToElement("Format-Volume -DriveLetter C")
        };
        var r1 = await tools.ExecutePowerToolAsync("pilot_run_powershell", destructive, cfg, CancellationToken.None);
        Assert.False(r1.Ok);

        var elevated = new Dictionary<string, JsonElement>
        {
            ["command"] = JsonSerializer.SerializeToElement("Get-Date"),
            ["elevated"] = JsonSerializer.SerializeToElement(true)
        };
        var r2 = await tools.ExecutePowerToolAsync("pilot_run_powershell", elevated, cfg, CancellationToken.None);
        Assert.False(r2.Ok);
        Assert.Contains("elevated", r2.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public void ShouldUseRunAsVerb_SkipsUacPromptWhenProcessAlreadyElevated(
        bool requestedElevated, bool alreadyElevated, bool expectedRunAs)
    {
        Assert.Equal(expectedRunAs, PcPilotPowerTools.ShouldUseRunAsVerb(requestedElevated, alreadyElevated));
    }

    [Fact]
    public void BuildElevatedTaskRegistrationScript_CreatesHighestRunLevelTaskWithWaitFlagAndNoEncodedCommand()
    {
        string ps = PcPilotPowerTools.BuildElevatedTaskRegistrationScript("UCC_Elevated_Launcher", @"UltimateControlCenter.exe");
        Assert.Contains("RunLevel", ps);
        Assert.Contains("Highest", ps);
        Assert.Contains("--wait-existing-exit", ps);
        Assert.DoesNotContain("-EncodedCommand", ps, StringComparison.OrdinalIgnoreCase);
    }
}
