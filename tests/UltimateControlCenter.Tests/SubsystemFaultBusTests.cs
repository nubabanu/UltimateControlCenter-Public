using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class SubsystemFaultBusTests
{
    [Fact]
    public void Record_DeduplicatesAndEscalatesAndResolvesCleanly()
    {
        SubsystemFaultBus.ClearAll(true);

        var f1 = SubsystemFaultBus.Record("UnitTestAudio", "Probe", new InvalidOperationException("Device disconnected"), "warn", "Reconnect DAC", "auto_heal_eq_apo");
        var f2 = SubsystemFaultBus.Record("UnitTestAudio", "Probe", new InvalidOperationException("Device disconnected"), "critical", "Reconnect DAC", "auto_heal_eq_apo");

        Assert.Equal(f1.Id, f2.Id);
        Assert.Equal(2, f2.Count);
        Assert.Equal("critical", f2.Severity);
        Assert.Equal(1, SubsystemFaultBus.GetUnresolvedCount(criticalOnly: true));

        int resolved = SubsystemFaultBus.ResolveBySubsystem("UnitTestAudio", "Probe", "Fixed by BIST");
        Assert.Equal(1, resolved);
        Assert.Equal(0, SubsystemFaultBus.GetUnresolvedCount());

        SubsystemFaultBus.ClearAll(true);
    }

    [Fact]
    public void SanitizeText_StripsPersonalPathsUserMachineAndTokens()
    {
        string user = Environment.UserName;
        string machine = Environment.MachineName;
        const string sample = "abc123def456";
        string dirty = $@"Failed on {machine} at C:\Users\{user}\Documents\secret.json with token={sample} and authorization=BearerXYZ";

        string clean = SubsystemFaultBus.SanitizeText(dirty);

        Assert.DoesNotContain(user, clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(machine, clean, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(sample, clean);
        Assert.DoesNotContain("BearerXYZ", clean);
        Assert.Contains("<USER>", clean);
        Assert.Contains("<PC>", clean);
        Assert.Contains("<REDACTED>", clean);
    }

    [Fact]
    public void RecordAutoHeal_TracksHealHistory()
    {
        var rec = SubsystemFaultBus.RecordAutoHeal("WatchdogTest", "ReAttach", "Auto-reattached test watcher");
        Assert.False(string.IsNullOrWhiteSpace(rec.Id));
        Assert.Equal("WatchdogTest", rec.Subsystem);
    }
}
