using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

[Collection("StaticChangeLedger")]
public sealed class FlightRecorderAndLedgerTests
{
    [Fact]
    public void FlightRecorder_CorrelatesDenseLlmLoadRightBeforeEvent6008PowerReset()
    {
        FlightRecorder.ClearAllForTest();
        FlightRecorder.RecordEvent("GPU", "SetGpuProfile", "Switching GPU profile: Quiet -> Tuned", "high-power");
        FlightRecorder.RecordEvent("LLM", "LoadDenseModel", "Loading large dense LLM (Qwen3.8-27B.gguf)", "high-power");

        var cor = FlightRecorder.CorrelateAroundTimestamp(DateTime.Now.AddSeconds(3), "Kernel-Power 41 / Event 6008 Unexpected Power Reset");

        Assert.Equal(2, cor.PrecedingEvents.Count);
        Assert.Contains("Dense LLM", cor.Verdict, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("gpu_safe_quiet", cor.SuggestedFixAction);
        FlightRecorder.ClearAllForTest();
    }

    [Fact]
    public void FlightRecorder_CorrelatesGpuOverclockBeforeTdr4101()
    {
        FlightRecorder.ClearAllForTest();
        FlightRecorder.RecordEvent("GPU", "SetGpuProfile", "Switching GPU profile: Stock -> Tuned", "high-power");

        var cor = FlightRecorder.CorrelateAroundTimestamp(DateTime.Now.AddSeconds(2), "Display TDR 4101 Driver Reset");

        Assert.Single(cor.PrecedingEvents);
        Assert.Equal("gpu_safe_and_clear_shaders", cor.SuggestedFixAction);
        FlightRecorder.ClearAllForTest();
    }

    [Fact]
    public void UnifiedChangeLedger_RecordsRevertsAndSanitizesPii()
    {
        UnifiedChangeLedger.ClearAllForTest();
        string user = Environment.UserName;
        var entry = UnifiedChangeLedger.RecordChange(
            "Audio / Equalizer APO",
            $@"C:\Users\{user}\config.txt",
            "Unhooked",
            "Hooked",
            "auto_heal_eq_apo");

        Assert.NotNull(UnifiedChangeLedger.FindById(entry.Id));
        Assert.False(entry.Reverted);

        UnifiedChangeLedger.MarkReverted(entry.Id);
        var after = UnifiedChangeLedger.FindById(entry.Id);
        Assert.NotNull(after);
        Assert.True(after!.Reverted);

        var sanitized = UnifiedChangeLedger.GetEntries(10, sanitize: true);
        Assert.Single(sanitized);
        Assert.DoesNotContain(user, sanitized[0].Target, StringComparison.OrdinalIgnoreCase);
        UnifiedChangeLedger.ClearAllForTest();
    }

    [Fact]
    public void PreflightPeHeader_InvalidOrTinyBinarySetsIsValidPeFalse()
    {
        string fp = Path.Combine(Path.GetTempPath(), "ucc_badpe_" + Guid.NewGuid().ToString("N")[..8] + ".exe");
        try
        {
            File.WriteAllBytes(fp, new byte[64]);
            var pe = SelfTroubleshootingWorkbenchService.InspectPeHeaderAndImports(fp);
            Assert.False(pe.IsValidPe);
        }
        finally { try { File.Delete(fp); } catch { } }
    }

    [Fact]
    public void PreflightPeHeader_DistinguishesValidX86VsX64Binaries()
    {
        string f32 = Path.Combine(Path.GetTempPath(), "ucc_x86_" + Guid.NewGuid().ToString("N")[..8] + ".dll");
        string f64 = Path.Combine(Path.GetTempPath(), "ucc_x64_" + Guid.NewGuid().ToString("N")[..8] + ".dll");
        try
        {
            byte[] MakePe(ushort machine)
            {
                var b = new byte[512];
                b[0] = 0x4D; b[1] = 0x5A;
                BitConverter.GetBytes(0x80).CopyTo(b, 0x3C);
                b[0x80] = 0x50; b[0x81] = 0x45;
                BitConverter.GetBytes(machine).CopyTo(b, 0x84);
                return b;
            }
            File.WriteAllBytes(f32, MakePe(0x014C));
            File.WriteAllBytes(f64, MakePe(0x8664));

            var pe32 = SelfTroubleshootingWorkbenchService.InspectPeHeaderAndImports(f32);
            var pe64 = SelfTroubleshootingWorkbenchService.InspectPeHeaderAndImports(f64);

            Assert.True(pe32.IsValidPe);
            Assert.False(pe32.Is64Bit);
            Assert.True(pe64.IsValidPe);
            Assert.True(pe64.Is64Bit);
        }
        finally
        {
            try { File.Delete(f32); } catch { }
            try { File.Delete(f64); } catch { }
        }
    }
}
