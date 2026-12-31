using System.Text.Json;
using Microsoft.Win32;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("StaticChangeLedger")]
public sealed class PcPilotReviewFixPassTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "UltimateControlCenter.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    // Critical #1: ucc_tool must NEVER bypass PcPilotPolicyEngine in Balanced/Custom modes
    [Fact]
    public void Fix01_UccTool_RunOsPowerShell_AndMutatingTools_RequireConfirmInBalancedMode()
    {
        var cfg = new PcPilotConfig(); // Balanced, AllowAutoPowerShell = false

        var psTool = new PilotAction { Kind = "ucc_tool", Tool = "run_os_powershell" };
        var dPs = PcPilotPolicyEngine.ClassifyAction(psTool, null, "Desktop", "explorer", cfg, isToolMutating: true);
        Assert.Equal(PilotTier.Confirm, dPs.Tier);

        var mutatingTool = new PilotAction { Kind = "ucc_tool", Tool = "manage_os_service_or_process" };
        var dMut = PcPilotPolicyEngine.ClassifyAction(mutatingTool, null, "Desktop", "explorer", cfg, isToolMutating: true);
        Assert.Equal(PilotTier.Confirm, dMut.Tier);

        var readOnlyTool = new PilotAction { Kind = "ucc_tool", Tool = "get_rig_status" };
        var dRead = PcPilotPolicyEngine.ClassifyAction(readOnlyTool, null, "Desktop", "explorer", cfg, isToolMutating: false);
        Assert.Equal(PilotTier.Auto, dRead.Tier);

        // FullControl auto-allows mutating UCC tools (including run_os_powershell when AllowAutoPowerShell=true)
        PcPilotPolicyEngine.ApplyPreset(cfg, "FullControl");
        Assert.Equal(PilotTier.Auto, PcPilotPolicyEngine.ClassifyAction(mutatingTool, null, "Desktop", "explorer", cfg, isToolMutating: true).Tier);
    }

    // Critical #2: Elevated wrapper must exit non-zero when a PowerShell cmdlet throws
    [Fact]
    public void Fix02_BuildElevatedWrapperScript_ExitsNonZeroOnPowerShellCmdletThrow()
    {
        string wrapped = PcPilotPowerTools.BuildElevatedWrapperScript("Throw 'boom'", "out.log");
        Assert.Contains("try {", wrapped);
        Assert.Contains("catch {", wrapped);
        Assert.Contains("exit 1", wrapped);
    }

    // Critical #3a: Block HKCU persistence keys (Run, RunOnce, StartupApproved, Winlogon, Software\Classes)
    [Theory]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", false)]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce", false)]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", false)]
    [InlineData(@"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon", false)]
    [InlineData(@"HKCU\Software\Classes\ucc-party\shell\open\command", false)]
    [InlineData(@"HKCU\Software\UltimateControlCenter\SafeTest", true)]
    public void Fix03_ValidateHkcuPath_BlocksStartupRunAndSoftwareClasses(string path, bool expectedSafe)
    {
        var (safe, _, _) = PcPilotPowerTools.ValidateHkcuPath(path);
        Assert.Equal(expectedSafe, safe);
    }

    // Critical #3b: Block secret directories WITHOUT trailing backslash, .env, *.key, user profile root; don't false-positive Program Files2
    [Fact]
    public void Fix03_ValidateRecyclePath_BlocksSecretFoldersWithoutTrailingSlashAndUserProfileRoot()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(profile).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, ".ssh")).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, ".aws")).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, "proj", ".env")).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, "cert.key")).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, "ntuser.dat")).Safe);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(profile, "AppData", "Roaming", "GitHub CLI", "hosts.yml")).Safe);

        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Assert.False(PcPilotPowerTools.ValidateRecyclePath(Path.Combine(pf, "SomeApp", "file.txt")).Safe);
        Assert.True(PcPilotPowerTools.ValidateRecyclePath(pf + "2\\custom\\file.txt").Safe);
    }

    // Critical #3c: Hardened Admin PowerShell guard catches quoted HKLM, System32, shadowcopy, nested encoded, Start-Process -Verb RunAs
    [Theory]
    [InlineData(@"Remove-Item -Recurse -Force C:\Windows\System32", false)]
    [InlineData(@"reg delete ""HKLM\SOFTWARE\Test"" /f", false)]
    [InlineData(@"wmic shadowcopy delete", false)]
    [InlineData(@"powershell -EncodedCommand AAA", false)]
    [InlineData(@"[Convert]::FromBase64String('abc')", false)]
    [InlineData(@"Start-Process cmd -Verb RunAs", false)]
    [InlineData(@"Get-Process | Select-Object -First 5 Name", true)]
    public void Fix03_ValidateAdminPowerShellSafety_BlocksElevatedBypassPatterns(string cmd, bool expectedSafe)
    {
        var (safe, _) = PcPilotPowerTools.ValidatePilotPowerShellSafety(cmd);
        Assert.Equal(expectedSafe, safe);
    }

    // Critical #3d: Verify registered Zero-UAC task exe path matches current process before exiting
    [Fact]
    public void Fix03_DoesTaskActionMatchCurrentExe_RejectsStaleMovedPortablePath()
    {
        Assert.True(PcPilotPowerTools.DoesTaskActionMatchCurrentExe(
            "\"D:\\GameTools\\ControlCenter\\UltimateControlCenter.exe\" --wait-existing-exit",
            @"D:\GameTools\ControlCenter\UltimateControlCenter.exe"));
        Assert.False(PcPilotPowerTools.DoesTaskActionMatchCurrentExe(
            "\"K:\\OldFolder\\UltimateControlCenter.exe\" --wait-existing-exit",
            @"D:\GameTools\ControlCenter\UltimateControlCenter.exe"));
    }

    // Critical #4: Status snapshot must report real OS RegisterHotKey results, not blindly cfg.Enabled
    [Fact]
    public void Fix04_HotkeyRegistrationStatus_ReflectsActualOsRegistrationFailure()
    {
        var svc = PcPilotService.CreateForTests(new DummyUia(), new DummyActuator(), new DummyLlm());
        svc.EnableForTests();
        svc.ReportHotkeyRegistration(hudRegistered: true, killSwitchRegistered: false, conflictNote: "Ctrl+Alt+Esc in use");

        string json = JsonSerializer.Serialize(svc.GetStatusSnapshot());
        using var doc = JsonDocument.Parse(json);
        var hk = doc.RootElement.GetProperty("hotkeys");
        Assert.True(hk.GetProperty("hudRegistered").GetBoolean());
        Assert.False(hk.GetProperty("killSwitchRegistered").GetBoolean());
        Assert.Contains("Ctrl+Alt+Esc", hk.GetProperty("conflictWarning").GetString() ?? "");
    }

    // Important #5 & #14: PcPilotPanel.vue uses askConfirm({ title, message, danger }) and tracks dirty state against SSE clobbering
    [Fact]
    public void Fix05_And_Fix14_PcPilotPanel_UsesOptionsAskConfirmAndGuardsDirtyFormsAgainstSse()
    {
        string vue = File.ReadAllText(Path.Combine(FindRepoRoot(), "ui-src", "src", "components", "PcPilotPanel.vue"));
        Assert.DoesNotContain("askConfirm(\n      'Enable FullControl", vue);
        Assert.Contains("title: 'Enable FullControl Autonomy Preset?'", vue);
        Assert.Contains("danger: true", vue);
        Assert.Contains("providerDirty", vue);
        Assert.Contains("resumeDirty", vue);
    }

    // Important #7: Live foreground anti-cheat check cannot be bypassed by stale caller process name
    [Fact]
    public void Fix07_Win32InputActuator_AlwaysChecksLiveForegroundAntiCheatEvenWithSafeCallerParam()
    {
        Assert.True(Win32InputActuator.IsBlockedByAntiCheat("notepad", "EasyAntiCheat_EOS"));
        Assert.True(Win32InputActuator.IsBlockedByAntiCheat("VALORANT-Win64-Shipping", "notepad"));
        Assert.False(Win32InputActuator.IsBlockedByAntiCheat("notepad", "notepad"));
    }

    // Important #9: Combined system+user prompt stays <= 4500 chars for ucc_cloud_turbo + sliding 24-rpm rate tracker
    [Fact]
    public void Fix09_BuildCompactPromptWithinTurboBudget_NeverExceeds4500CharsAndTracksRateWindow()
    {
        string hugeTree = new string('A', 4000);
        string bigSys = new string('S', 1800);
        var (trimmedSys, trimmedUser) = PcPilotService.TrimPromptsForBudget(bigSys, "My Goal", 1, 20, hugeTree, new List<string> { new string('H', 600) }, maxCombinedChars: 4500);
        Assert.True(trimmedSys.Length + trimmedUser.Length <= 4500, $"Got {trimmedSys.Length + trimmedUser.Length}");
        Assert.True(AiHybridRouterAndVisionService.TryAcquireTurboPilotSlot(maxPerMinute: 24));
    }

    // Important #10: English "password" / "passcode" in SensitivePrivacyWindowRx + store checkout titles
    [Fact]
    public void Fix10_PrePerceptionPrivacy_BlocksEnglishPasswordWindowTitleAndStoreCheckout()
    {
        var cfg = new PcPilotConfig { PrePerceptionPrivacyShield = true };
        var d1 = PcPilotPolicyEngine.CheckPrePerceptionPrivacy(null, "Change Password - Settings", "app", cfg);
        Assert.Equal(PilotTier.PauseHuman, d1.Tier);

        var click = new PilotAction { Kind = "vision_click", X = 100, Y = 100 };
        var d2 = PcPilotPolicyEngine.ClassifyAction(click, null, "Steam Store - Checkout", "steamwebhelper", cfg);
        Assert.Equal(PilotTier.Confirm, d2.Tier);
    }

    // Important #12: HKCU registry write creates a real revertable ledger entry preserving ExpandString & unset deletion
    [Fact]
    public async Task Fix12_RegistrySetHkcu_RecordsRevertableLedgerEntryAndRestoresUnsetOrPreviousExpandString()
    {
        UnifiedChangeLedger.ClearAllForTest();
        string testSubKey = $@"Software\UltimateControlCenter\PilotRevertTest_{Guid.NewGuid():N}";
        var tools = new PcPilotPowerTools(new ProcessRunner());
        var cfg = new PcPilotConfig { AllowAutoRegistryWrite = true };
        try
        {
            // 1. Value originally unset -> write -> revert should DELETE value
            var args1 = new Dictionary<string, JsonElement>
            {
                ["path"] = JsonSerializer.SerializeToElement($@"HKCU\{testSubKey}"),
                ["name"] = JsonSerializer.SerializeToElement("NewKey"),
                ["value"] = JsonSerializer.SerializeToElement("v1"),
                ["valueKind"] = JsonSerializer.SerializeToElement("String")
            };
            var (ok1, _) = await tools.ExecutePowerToolAsync("pilot_registry_set_hkcu", args1, cfg, CancellationToken.None);
            Assert.True(ok1);
            var entry1 = UnifiedChangeLedger.GetEntries(5, sanitize: false).First();
            Assert.Equal("pilot_registry_restore", entry1.RevertAction);
            var (revOk1, _) = PcPilotPowerTools.RestoreHkcuRegistryFromLedger(entry1.RevertParams);
            Assert.True(revOk1);
            using (var k = Registry.CurrentUser.OpenSubKey(testSubKey))
                Assert.Null(k?.GetValue("NewKey"));

            // 2. Existing ExpandString -> overwrite -> revert preserves unexpanded %USERPROFILE% + ExpandString kind
            using (var k = Registry.CurrentUser.CreateSubKey(testSubKey, writable: true))
                k!.SetValue("ExpKey", @"%USERPROFILE%\Custom", RegistryValueKind.ExpandString);

            var args2 = new Dictionary<string, JsonElement>
            {
                ["path"] = JsonSerializer.SerializeToElement($@"HKCU\{testSubKey}"),
                ["name"] = JsonSerializer.SerializeToElement("ExpKey"),
                ["value"] = JsonSerializer.SerializeToElement("overwritten"),
                ["valueKind"] = JsonSerializer.SerializeToElement("String")
            };
            var (ok2, _) = await tools.ExecutePowerToolAsync("pilot_registry_set_hkcu", args2, cfg, CancellationToken.None);
            Assert.True(ok2);
            var entry2 = UnifiedChangeLedger.GetEntries(5, sanitize: false).First();
            var (revOk2, _) = PcPilotPowerTools.RestoreHkcuRegistryFromLedger(entry2.RevertParams);
            Assert.True(revOk2);
            using (var k = Registry.CurrentUser.OpenSubKey(testSubKey))
            {
                Assert.Equal(RegistryValueKind.ExpandString, k!.GetValueKind("ExpKey"));
                Assert.Equal(@"%USERPROFILE%\Custom", k.GetValue("ExpKey", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString());
            }
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(testSubKey, throwOnMissingSubKey: false); } catch { }
            UnifiedChangeLedger.ClearAllForTest();
        }
    }

    // Important #13: ShouldPauseForGaming respects AutoPauseWhileGaming=false and excludes browsers/media players
    [Fact]
    public void Fix13_ShouldPauseForGaming_RespectsToggleAndExcludesBrowsersAndMediaPlayers()
    {
        var svc = PcPilotService.CreateForTests(new DummyUia(), new DummyActuator(), new DummyLlm(), isGamingResolver: () => true);
        svc.EnableForTests();
        Assert.True(svc.ShouldPauseForGaming());

        svc.UpdateConfig(JsonSerializer.SerializeToElement(new { autoPauseWhileGaming = false }));
        Assert.False(svc.ShouldPauseForGaming());

        Assert.False(NativeAutomationWatchersService.IsFullscreenProcessGameCandidate("mpv"));
        Assert.False(NativeAutomationWatchersService.IsFullscreenProcessGameCandidate("chrome"));
        Assert.True(NativeAutomationWatchersService.IsFullscreenProcessGameCandidate("eldenring"));
    }

    // Important #15: Stuck "running" chores reset back to "queued" on startup reload
    [Fact]
    public void Fix15_LoadStateFromDisk_ResetsStuckRunningChoresToQueuedOnRestart()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"ucc_pilot_queue_reload_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tmpDir, "pc-pilot-queue.json"),
                "{\"enabled\":true,\"items\":[{\"id\":\"c1\",\"goal\":\"Audit\",\"playbook\":\"visual_qa\",\"status\":\"running\"}]}");
            var svc = PcPilotService.CreateForTestsWithDir(new DummyUia(), new DummyActuator(), new DummyLlm(), tmpDir);
            var items = svc.GetChoreQueue();
            Assert.Single(items);
            Assert.Equal("queued", items[0].Status);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    // Important #16 (re-graded Minor #1): Casual Q&A with "open source" or "apply to" must route to ai_chat
    [Theory]
    [InlineData("Which open source player should I use?", true, false, "ai_chat")]
    [InlineData("Does this setting apply to TV mode?", true, false, "ai_chat")]
    [InlineData("Open Steam and install the mod for Elden Ring", true, false, "pilot_mission")]
    public void Fix16_ClassifyVoiceIntent_DoesNotHijackCasualQuestionsContainingOpenOrApply(
        string transcript, bool enabled, bool gaming, string expected)
    {
        Assert.Equal(expected, MobileRemoteAndVoiceAlertsService.ClassifyVoiceIntent(transcript, enabled, gaming));
    }

    private sealed class DummyUia : IDesktopUiaProvider
    {
        public IReadOnlyList<DesktopWindowInfo> ListTopLevelWindows() => Array.Empty<DesktopWindowInfo>();
        public UiSnapshot CaptureForegroundSnapshot(int maxElements = 80, int maxDepth = 6, int timeoutMs = 1500) => new();
        public string FormatCompactTree(UiSnapshot snapshot, int maxChars = 4000) => "";
    }

    private sealed class DummyActuator : IDesktopInputActuator
    {
        public (bool Ok, string Message) ClickAbsolute(int x, int y, string b = "left", bool dbl = false, string? p = null) => (true, "ok");
        public (bool Ok, string Message) TypeUnicodeText(string text, string? p = null) => (true, "ok");
        public (bool Ok, string Message) SendHotkeyChord(string chord, string? p = null) => (true, "ok");
        public (bool Ok, string Message) ScrollWheel(int delta, string? p = null) => (true, "ok");
        public (bool Ok, string Message) FocusWindow(IntPtr hwnd) => (true, "ok");
        public void ReleaseAllModifierKeys() { }
        public (int X, int Y) GetCursorPosition() => (500, 500);
    }

    private sealed class DummyLlm : IPilotLlmClient
    {
        public Task<(bool Ok, string RawJson, string ProviderUsed, string? Error)> CompleteStepAsync(
            string sys, string usr, string? img, PcPilotConfig cfg, CancellationToken ct)
            => Task.FromResult<(bool, string, string, string?)>((true, "{\"kind\":\"done\"}", "dummy", null));
    }
}
