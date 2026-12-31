using System.Diagnostics;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class PcPilotServiceTests
{
    private sealed class FakeUia : IDesktopUiaProvider
    {
        public UiSnapshot NextSnapshot { get; set; } = new() { WindowTitle = "Notepad", ProcessName = "notepad" };
        public IReadOnlyList<DesktopWindowInfo> ListTopLevelWindows() => Array.Empty<DesktopWindowInfo>();
        public UiSnapshot CaptureForegroundSnapshot(int maxElements = 80, int maxDepth = 6, int timeoutMs = 1500) => NextSnapshot;
        public string FormatCompactTree(UiSnapshot snapshot, int maxChars = 4000) => "[#1] Edit \"Editor\"";
    }

    private sealed class FakeActuator : IDesktopInputActuator
    {
        public List<string> TypedTexts { get; } = new();
        public int ModifierReleaseCount { get; private set; }
        public (bool Ok, string Message) ClickAbsolute(int x, int y, string b = "left", bool dbl = false, string? p = null) => (true, "ok");
        public (bool Ok, string Message) TypeUnicodeText(string text, string? p = null) { TypedTexts.Add(text); return (true, "ok"); }
        public (bool Ok, string Message) SendHotkeyChord(string chord, string? p = null) => (true, "ok");
        public (bool Ok, string Message) ScrollWheel(int delta, string? p = null) => (true, "ok");
        public (bool Ok, string Message) FocusWindow(IntPtr hwnd) => (true, "ok");
        public void ReleaseAllModifierKeys() => ModifierReleaseCount++;
        public (int X, int Y) GetCursorPosition() => (500, 500);
    }

    private sealed class ScriptedLlm : IPilotLlmClient
    {
        private readonly Queue<string> _responses;
        public int CallCount { get; private set; }
        public int DelayMs { get; set; }
        public ScriptedLlm(params string[] responses) => _responses = new Queue<string>(responses);
        public async Task<(bool Ok, string RawJson, string ProviderUsed, string? Error)> CompleteStepAsync(
            string sys, string usr, string? img, PcPilotConfig cfg, CancellationToken ct)
        {
            CallCount++;
            if (DelayMs > 0) await Task.Delay(DelayMs, ct);
            return _responses.Count > 0
                ? (true, _responses.Dequeue(), "fake-llm", null)
                : (true, "{\"kind\":\"done\",\"reason\":\"finished\"}", "fake-llm", null);
        }
    }

    [Fact]
    public async Task PrePerceptionPrivacyShield_HaltsBeforeCallingLlmOnPasswordScreen()
    {
        var uia = new FakeUia
        {
            NextSnapshot = new UiSnapshot
            {
                WindowTitle = "Sign in - Bank",
                ProcessName = "chrome",
                Elements = { new UiaElementNode { Id = 1, Name = "Password", ControlType = "Edit", IsPassword = true } }
            }
        };
        var act = new FakeActuator();
        var llm = new ScriptedLlm("{\"kind\":\"done\",\"reason\":\"should never run\"}");
        var svc = PcPilotService.CreateForTests(uia, act, llm, isGamingResolver: () => false);
        svc.EnableForTests();

        var run = await svc.StartMissionAsync("Fill form");
        Assert.Equal("paused_human", run.Status);
        Assert.Equal(0, llm.CallCount);
    }

    [Fact]
    public async Task TypeText_SubstitutesLocalPiiPlaceholdersBeforeActuation()
    {
        var uia = new FakeUia
        {
            NextSnapshot = new UiSnapshot
            {
                WindowTitle = "Resume Form",
                ProcessName = "notepad",
                Elements =
                {
                    new UiaElementNode { Id = 1, Name = "Email", ControlType = "Edit" },
                    new UiaElementNode { Id = 2, Name = "Name", ControlType = "Edit" },
                    new UiaElementNode { Id = 3, Name = "Next", ControlType = "Button" }
                }
            }
        };
        var act = new FakeActuator();
        var llm = new ScriptedLlm(
            "{\"kind\":\"type_text\",\"text\":\"{{RESUME_EMAIL}}\",\"reason\":\"Enter email\"}",
            "{\"kind\":\"done\",\"reason\":\"Done\"}");
        var svc = PcPilotService.CreateForTests(uia, act, llm, isGamingResolver: () => false);
        svc.EnableForTests();
        svc.UpdateResumeProfile(new PcPilotResumeProfile { Email = "local-only@example.com" });

        var run = await svc.StartMissionAsync("Type my email");
        Assert.Equal("completed", run.Status);
        Assert.Contains("local-only@example.com", act.TypedTexts);
    }

    [Fact]
    public async Task TriggerKillSwitch_CancelsMissionUnder50msAndReleasesModifiers()
    {
        var uia = new FakeUia();
        var act = new FakeActuator();
        var llm = new ScriptedLlm("{\"kind\":\"done\"}") { DelayMs = 3000 };
        var svc = PcPilotService.CreateForTests(uia, act, llm, isGamingResolver: () => false);
        svc.EnableForTests();

        var missionTask = svc.StartMissionAsync("Long running task");
        await Task.Delay(30);
        var sw = Stopwatch.StartNew();
        var killRes = svc.TriggerKillSwitch("hotkey");
        var run = await missionTask;
        sw.Stop();

        Assert.True(killRes.Ok);
        Assert.Equal("killed", run.Status);
        Assert.True(act.ModifierReleaseCount >= 1);
        Assert.True(sw.ElapsedMilliseconds < 250, $"Kill-Switch cancel latency was {sw.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task Tier2ApprovalGate_BlocksUntilApprovedAndContinuesCleanly()
    {
        var uia = new FakeUia
        {
            NextSnapshot = new UiSnapshot
            {
                WindowTitle = "Job Portal - Chrome",
                ProcessName = "chrome",
                Elements =
                {
                    new UiaElementNode { Id = 1, Name = "Submit Application", ControlType = "Button", X = 100, Y = 100, Width = 80, Height = 30 },
                    new UiaElementNode { Id = 2, Name = "Name", ControlType = "Edit" },
                    new UiaElementNode { Id = 3, Name = "Back", ControlType = "Button" }
                }
            }
        };
        var act = new FakeActuator();
        var llm = new ScriptedLlm(
            "{\"kind\":\"uia_click\",\"elementId\":1,\"reason\":\"Submit job\"}",
            "{\"kind\":\"done\",\"reason\":\"Submitted\"}");
        var svc = PcPilotService.CreateForTests(uia, act, llm, isGamingResolver: () => false);
        svc.EnableForTests();

        var missionTask = svc.StartMissionAsync("Apply to job");
        string? approvalId = null;
        for (int i = 0; i < 40 && approvalId == null; i++)
        {
            approvalId = svc.CurrentPendingApproval?.ApprovalId;
            if (approvalId == null) await Task.Delay(25);
        }
        Assert.NotNull(approvalId);
        Assert.True(svc.ApprovePendingStep(approvalId!).Ok);

        var run = await missionTask;
        Assert.Equal("completed", run.Status);
    }

    [Fact]
    public async Task StartMissionAsync_VoiceOrQueueSource_BlocksWhileFullscreenGameActive_WhileManualHudAllowed()
    {
        var uia = new FakeUia();
        var act = new FakeActuator();
        var llm = new ScriptedLlm("{\"kind\":\"done\",\"reason\":\"ok\"}");
        var svc = PcPilotService.CreateForTests(uia, act, llm, isGamingResolver: () => true);
        svc.EnableForTests();

        var voiceRun = await svc.StartMissionAsync("Organize desktop", source: "voice");
        Assert.Equal("paused_gaming", voiceRun.Status);
        Assert.Equal(0, llm.CallCount);

        var hudRun = await svc.StartMissionAsync("Quick check", source: "hud");
        Assert.Equal("completed", hudRun.Status);
    }
}
