using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using Fields = System.Collections.Generic.IReadOnlyDictionary<string, string?>;

namespace UltimateControlCenter.Services;

// On-demand, local inventory. No serials, machine identifiers, settings writes or scheduled tests.
internal static class FirmwareEvidence
{
    internal sealed record Inventory<T>(string Source, string State, T[] Items);
    internal sealed record Board(string? Maker, string? Model, string? Revision);
    internal sealed record Bios(string? Maker, string? Version, string? ReleaseDate);
    internal sealed record Processor(string? Name, int? Cores, int? Threads);
    internal sealed record Adapter(string? Name, string? Driver, string? DriverDate, int? DeviceCode);
    internal sealed record Module(string? Slot, string? Maker, string? Part, double? CapacityGiB,
        string? Type, int? ConfiguredMt, int? ConfiguredMv);
    internal sealed record Diagnostic(string State, int? EventId = null, DateTimeOffset? LoggedUtc = null);
    internal sealed record Snapshot(DateTimeOffset SampledUtc, Inventory<Board> Boards, Inventory<Bios> Bios,
        Inventory<Processor> Processors, Inventory<Adapter> Adapters, Inventory<Module> Memory, Diagnostic MemoryTest)
    {
        // These are not established by SMBIOS rates, processor names or previous test results.
        public string MemoryProfile => "unknown";
        public string CpuBoostPolicy => "unknown";
        public string CurveOptimizer => "unknown";
        public string FirmwareFanPolicy => "unknown";
    }

    private const string Provider = "Microsoft-Windows-MemoryDiagnostics-Results";

    internal static Snapshot Read() => Collect(ReadRows, ReadMemoryTest, DateTimeOffset.UtcNow);

    internal static object Verification(Snapshot report)
    {
        bool complete = new[] { report.Boards.State, report.Bios.State, report.Processors.State,
                report.Adapters.State, report.Memory.State }.All(s => s == "read");
        bool deviceWarning = report.Adapters.Items.Any(gpu => gpu.DeviceCode is not 0);
        string summary = !complete ? "Some Windows inventory is unavailable." :
            deviceWarning ? "Review display device status in Live monitor." : "Windows inventory read.";
        return new { ok = complete && !deviceWarning, report,
            message = summary + " No settings changed. Check memory and tuning separately." };
    }

    private static bool Unavailable(Exception ex) =>
        ex is ManagementException or EventLogException or UnauthorizedAccessException or IOException or
            System.Security.SecurityException or System.Runtime.InteropServices.COMException or
            InvalidOperationException or ArgumentException or NotSupportedException or TimeoutException or
            System.ComponentModel.Win32Exception;

    private static IEnumerable<Fields> ReadRows(string source, string[] fields)
    {
        using var search = new ManagementObjectSearcher($"SELECT {string.Join(',', fields)} FROM {source}");
        search.Options.Timeout = TimeSpan.FromSeconds(2);
        search.Options.ReturnImmediately = true;
        search.Options.Rewindable = false;
        using var rows = search.Get();
        foreach (ManagementObject item in rows)
        using (item)
        {
            var values = new Dictionary<string, string?>();
            foreach (string field in fields)
            {
                try { values[field] = Convert.ToString(item[field], CultureInfo.InvariantCulture); }
                catch (ManagementException) { values[field] = null; }
            }
            yield return values;
        }
    }

    private static Diagnostic ReadMemoryTest()
    {
        // The Windows provider publishes detailed and summary events. Use the newest
        // result, including cancellations, and exclude event 2001 (raw diagnostic data).
        const string query = "*[System[Provider[@Name='" + Provider +
            "'] and (EventID=1101 or EventID=1102 or EventID=1103 or EventID=1104 or EventID=1201 or EventID=1202)]]";
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query)
        {
            ReverseDirection = true
        });
        using var entry = reader.ReadEvent(TimeSpan.FromSeconds(2));
        if (entry == null) return new("not-found");
        return DecodeResult(entry.ProviderName, entry.Id, entry.TimeCreated?.ToUniversalTime());
    }

    internal static Diagnostic DecodeResult(string? provider, int eventId, DateTimeOffset? loggedUtc)
    {
        if (!string.Equals(provider, Provider, StringComparison.OrdinalIgnoreCase)) return new("unknown");
        string result = eventId switch
        {
            1101 or 1201 => "no-errors-reported",
            1102 or 1202 => "errors-reported",
            1103 => "cancelled",
            1104 => "incomplete",
            _ => "unknown"
        };
        return new(result, eventId, loggedUtc?.ToUniversalTime());
    }

    private static string? Field(Fields row, string name)
    {
        string? raw = row.GetValueOrDefault(name)?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.ToUpperInvariant() is "UNKNOWN" or "N/A" or "NONE" or
            "NOT SPECIFIED" or "TO BE FILLED BY O.E.M." or "DEFAULT STRING" or "SYSTEM PRODUCT NAME" or "SYSTEM VERSION")
            return null;
        return raw.Length > 160 ? raw[..160] : raw;
    }

    private static int? Number(Fields row, string name, int min = 1, int max = 65534) =>
        int.TryParse(Field(row, name), NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
        n >= min && n <= max ? n : null;

    // DMTF date strings include an offset. Keep the calendar date exactly as supplied.
    private static string? Date(Fields row, string field)
    {
        string? value = Field(row, field);
        return value is { Length: >= 8 } && DateOnly.TryParseExact(value.AsSpan(0, 8), "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    // DMTF SMBIOS Type 17, Memory Device. The configured transfer rate is neither
    // an effective bandwidth measurement nor an indication of a specific profile.
    private static Module ReadModule(Fields row)
    {
        string? type = Number(row, "SMBIOSMemoryType") switch
        {
            18 => "DDR", 19 => "DDR2", 24 => "DDR3", 26 => "DDR4", 34 => "DDR5",
            27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4", 35 => "LPDDR5",
            _ => null
        };
        double? capacity = long.TryParse(Field(row, "Capacity"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var bytes) && bytes > 0 ? Math.Round(bytes / 1073741824d, 2) : null;
        var bank=Field(row, "BankLabel");
        var slot=Field(row, "DeviceLocator");
        var location=string.IsNullOrEmpty(bank)?slot:string.IsNullOrEmpty(slot)?bank:$"{bank} · {slot}";
        return new(location, Field(row, "Manufacturer"), Field(row, "PartNumber"),
            capacity, type, Number(row, "ConfiguredClockSpeed"), Number(row, "ConfiguredVoltage"));
    }

    internal static Snapshot Collect(Func<string, string[], IEnumerable<Fields>> query,
        Func<Diagnostic> history, DateTimeOffset sampledUtc)
    {
        Inventory<T> ReadSource<T>(string source, string[] fields, Func<Fields, T> convert)
        {
            try
            {
                var items = query(source, fields).Select(convert).ToArray();
                return new(source, items.Length == 0 ? "empty" : "read", items);
            }
            catch (Exception ex) when (Unavailable(ex)) { return new(source, "unavailable", []); }
        }

        Diagnostic test;
        try { test = history(); }
        catch (Exception ex) when (Unavailable(ex)) { test = new("unavailable"); }

        return new(sampledUtc.ToUniversalTime(),
            ReadSource("Win32_BaseBoard", ["Manufacturer", "Product", "Version"],
                row => new Board(Field(row, "Manufacturer"), Field(row, "Product"), Field(row, "Version"))),
            ReadSource("Win32_BIOS", ["Manufacturer", "SMBIOSBIOSVersion", "ReleaseDate"],
                row => new Bios(Field(row, "Manufacturer"), Field(row, "SMBIOSBIOSVersion"), Date(row, "ReleaseDate"))),
            ReadSource("Win32_Processor", ["Name", "NumberOfCores", "NumberOfLogicalProcessors"],
                row => new Processor(Field(row, "Name"), Number(row, "NumberOfCores"), Number(row, "NumberOfLogicalProcessors"))),
            ReadSource("Win32_VideoController", ["Name", "DriverVersion", "DriverDate", "ConfigManagerErrorCode"],
                row => new Adapter(Field(row, "Name"), Field(row, "DriverVersion"), Date(row, "DriverDate"),
                    Number(row, "ConfigManagerErrorCode", 0))),
            ReadSource("Win32_PhysicalMemory",
                ["BankLabel", "DeviceLocator", "Manufacturer", "PartNumber", "Capacity", "SMBIOSMemoryType", "ConfiguredClockSpeed", "ConfiguredVoltage"],
                ReadModule),
            test);
    }
}
