using System.Text.Json;
using UltimateControlCenter.Services;
using Xunit;
using Fields = System.Collections.Generic.IReadOnlyDictionary<string, string?>;

namespace UltimateControlCenter.Tests;

public sealed class FirmwareEvidenceTests
{
    private const string Provider = "Microsoft-Windows-MemoryDiagnostics-Results";
    private static readonly DateTimeOffset Stamp = new(2026, 8, 4, 17, 15, 0, TimeSpan.FromHours(2));

    [Theory]
    [InlineData("0", false, true)]
    [InlineData("43", false, false)]
    [InlineData(null, false, false)]
    [InlineData("0", true, false)]
    public void ReadOnlyVerificationDistinguishesUnavailableAndFaultedDevices(string? code, bool empty, bool expected)
    {
        IEnumerable<Fields> Query(string source, string[] fields) =>
            empty && source == "Win32_BIOS" ? [] :
            [new Dictionary<string, string?> { ["ConfigManagerErrorCode"] = code }];
        var state = FirmwareEvidence.Collect(Query, () => new("not-found"), Stamp);
        var report = JsonSerializer.SerializeToElement(FirmwareEvidence.Verification(state), UccJson.Web);
        Assert.Equal(expected, report.GetProperty("ok").GetBoolean());
        Assert.Contains("No settings changed", report.GetProperty("message").GetString());
        Assert.Equal("unknown", report.GetProperty("report").GetProperty("memoryProfile").GetString());
    }

    [Theory]
    [InlineData(1101, "no-errors-reported")]
    [InlineData(1102, "errors-reported")]
    [InlineData(1103, "cancelled")]
    [InlineData(1104, "incomplete")]
    [InlineData(1201, "no-errors-reported")]
    [InlineData(1202, "errors-reported")]
    [InlineData(2001, "unknown")]
    public void OnlyTheWindowsResultProviderCanReportAMemoryOutcome(int id, string expected)
    {
        var result = FirmwareEvidence.DecodeResult(Provider, id, Stamp);
        Assert.Equal(expected, result.State);
        Assert.Equal(id, result.EventId);
        Assert.Equal(Stamp.ToUniversalTime(), result.LoggedUtc);
        Assert.Equal(TimeSpan.Zero, result.LoggedUtc!.Value.Offset);
        var unrelated = FirmwareEvidence.DecodeResult("Other", id, Stamp);
        Assert.Equal("unknown", unrelated.State);
        Assert.Null(unrelated.EventId);
        Assert.Null(unrelated.LoggedUtc);
    }

    [Fact]
    public void CurrentInventoryDoesNotImplyABiosSettingOrAMatchingHistoricalTest()
    {
        static IEnumerable<Fields> Query(string source, string[] fields)
        {
            Assert.DoesNotContain("SerialNumber", fields);
            Assert.DoesNotContain("UUID", fields);
            Assert.DoesNotContain("PNPDeviceID", fields);
            return source switch
            {
                "Win32_BaseBoard" => [new Dictionary<string,string?>
                    { ["Manufacturer"]=" OEM ", ["Product"]="Board 1", ["Version"]="Rev A", ["SerialNumber"]="PRIVATE-BOARD" }],
                "Win32_BIOS" => [new Dictionary<string,string?>
                    { ["SMBIOSBIOSVersion"]="F30", ["ReleaseDate"]="20240229000000.000000+600" }],
                "Win32_Processor" => [new Dictionary<string,string?>
                    { ["Name"]="Processor", ["NumberOfCores"]="6", ["NumberOfLogicalProcessors"]="12" }],
                "Win32_VideoController" =>
                [
                    new Dictionary<string,string?> { ["Name"]="Integrated", ["ConfigManagerErrorCode"]="0" },
                    new Dictionary<string,string?> { ["Name"]="Discrete", ["DriverVersion"]="1.2.3.4", ["DriverDate"]="20260301000000.000000-480" }
                ],
                "Win32_PhysicalMemory" =>
                [
                    new Dictionary<string,string?> { ["DeviceLocator"]="A2", ["Capacity"]="17179869184", ["SMBIOSMemoryType"]="34",
                        ["ConfiguredClockSpeed"]="4800", ["ConfiguredVoltage"]="1100", ["SerialNumber"]="PRIVATE-MEMORY" },
                    new Dictionary<string,string?> { ["BankLabel"]="Channel B",["DeviceLocator"]="B2", ["SMBIOSMemoryType"]="26", ["ConfiguredClockSpeed"]="3200" }
                ],
                _ => throw new Xunit.Sdk.XunitException("An unexpected inventory source was queried.")
            };
        }
        var state = FirmwareEvidence.Collect(Query, () => FirmwareEvidence.DecodeResult(Provider, 1201, Stamp.AddDays(-90)), Stamp);
        Assert.Equal("OEM", Assert.Single(state.Boards.Items).Maker);
        Assert.Equal("2024-02-29", Assert.Single(state.Bios.Items).ReleaseDate);
        Assert.Equal(12, Assert.Single(state.Processors.Items).Threads);
        Assert.Equal(2, state.Adapters.Items.Length);
        Assert.Equal(0, state.Adapters.Items[0].DeviceCode);
        Assert.Null(state.Adapters.Items[1].DeviceCode);
        Assert.Equal("2026-03-01", state.Adapters.Items[1].DriverDate);
        Assert.Equal("1.2.3.4", state.Adapters.Items[1].Driver);
        Assert.Equal(2, state.Memory.Items.Length);
        Assert.Equal("DDR5", state.Memory.Items[0].Type);
        Assert.Equal(16d, state.Memory.Items[0].CapacityGiB);
        Assert.Equal(4800, state.Memory.Items[0].ConfiguredMt);
        Assert.Equal(1100, state.Memory.Items[0].ConfiguredMv);
        Assert.Equal("Channel B · B2",state.Memory.Items[1].Slot);
        Assert.Equal("DDR4", state.Memory.Items[1].Type);
        Assert.Equal("unknown", state.MemoryProfile);
        Assert.Equal("unknown", state.CpuBoostPolicy);
        Assert.Equal("unknown", state.CurveOptimizer);
        Assert.Equal("unknown", state.FirmwareFanPolicy);
        Assert.Equal(Stamp.AddDays(-90).ToUniversalTime(), state.MemoryTest.LoggedUtc);
        string json = JsonSerializer.Serialize(state, UccJson.Web);
        Assert.DoesNotContain("PRIVATE-", json);
        Assert.Contains("\"capacityGiB\":16", json);
    }

    [Fact]
    public void MissingFieldsAndUnavailableSourcesStaySeparate()
    {
        static IEnumerable<Fields> Query(string source, string[] _) => source switch
        {
            "Win32_BaseBoard" => throw new UnauthorizedAccessException("PRIVATE-CONTEXT"),
            "Win32_BIOS" => [new Dictionary<string,string?> { ["ReleaseDate"]="20251301", ["Manufacturer"]="To be filled by O.E.M." }],
            "Win32_VideoController" => throw new TimeoutException(),
            "Win32_PhysicalMemory" => [new Dictionary<string,string?> { ["ConfiguredClockSpeed"]="65535",
                ["Speed"]="6000", ["ConfiguredVoltage"]="0", ["Capacity"]="-1", ["SMBIOSMemoryType"]="999" }],
            _ => []
        };
        var state = FirmwareEvidence.Collect(Query, () => throw new UnauthorizedAccessException("PRIVATE-CONTEXT"), Stamp);
        Assert.Equal("unavailable", state.Boards.State);
        Assert.Empty(state.Boards.Items);
        Assert.Equal("empty", state.Processors.State);
        Assert.Equal("unavailable", state.Adapters.State);
        Assert.Equal("read", state.Bios.State);
        Assert.Null(Assert.Single(state.Bios.Items).ReleaseDate);
        Assert.Null(Assert.Single(state.Bios.Items).Maker);
        var module = Assert.Single(state.Memory.Items);
        Assert.Null(module.ConfiguredMt);
        Assert.Null(module.ConfiguredMv);
        Assert.Null(module.CapacityGiB);
        Assert.Null(module.Type);
        Assert.Equal("unavailable", state.MemoryTest.State);
        Assert.Null(state.MemoryTest.LoggedUtc);
        Assert.DoesNotContain("PRIVATE-", JsonSerializer.Serialize(state, UccJson.Web));
    }
}
