using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class RtssManagedStateTests
{
    [Theory]
    [InlineData("VRR_64HZ", false, true)]
    [InlineData("VRR_0064HZ", false, true)]
    [InlineData("VRR_164HZ", false, false)]
    [InlineData("CUSTOM_64FPS", false, false)]
    [InlineData("CUSTOM_64FPS", true, true)]
    [InlineData("4K240", true, true)]
    [InlineData("FHD480", true, true)]
    [InlineData("TV120", false, false)]
    public void GuardManagedWritesAndFallbackRefresh(string mode, bool managed, bool useTask)
        => Assert.Equal(useTask, NativeAutomationWatchersService.RequiresRtssTask(mode, managed));

    [Fact]
    public void GuardedInstallerCanRunBeforeFirstSuccessfulProfileWrite()
    {
        const string installed = "$StateSubKey = 'LastAppliedV1'\r\nif (-not (Test-RtssDisplayMode $chosen)) { exit 2 }\r\n";
        string bundled = installed.ReplaceLineEndings("\n");
        Assert.True(NativeAutomationWatchersService.RequiresRtssTask("VRR_64HZ", false));
        Assert.True(NativeAutomationWatchersService.MatchesRtssScript(installed, bundled));
        Assert.False(NativeAutomationWatchersService.MatchesRtssScript("legacy", bundled));
        Assert.False(NativeAutomationWatchersService.MatchesRtssScript(installed + "exit 0", bundled));
        Assert.False(NativeAutomationWatchersService.MatchesRtssScript("legacy", "legacy"));
    }

    [Fact]
    public void TaskMustPointAtTheCheckedScriptAndForwardMode()
    {
        string host = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        const string script = @"C:\fixture with spaces\Set-RtssCaps.ps1";
        const string args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\" $(Arg0)";
        Assert.True(NativeAutomationWatchersService.MatchesRtssAction(host, args, script));
        Assert.False(NativeAutomationWatchersService.MatchesRtssAction(host, args, "old.ps1"));
        Assert.False(NativeAutomationWatchersService.MatchesRtssAction(host, args.Replace("$(Arg0)", "auto"), script));
        Assert.False(NativeAutomationWatchersService.MatchesRtssAction("other.exe", args, script));
    }

    [Theory]
    [InlineData("previous", 3, 0, null)]
    [InlineData("", 3, 0, null)]
    [InlineData("new", 2, 0, null)]
    [InlineData("new", 4, 0, null)]
    [InlineData("new", 3, 1, false)]
    [InlineData("new", 3, 2, false)]
    [InlineData("new", 3, 0, true)]
    public void OnlyFreshFinishedRunCanClearPending(string last, int state, int code, bool? success)
        => Assert.Equal(success, NativeAutomationWatchersService.RtssTaskCompletion("previous", last, state, code));
}
