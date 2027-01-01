using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateControlCenter.Services;

internal sealed record LiveGpuProcess(int Pid, string Device, double? DedicatedMb, double? SharedMb,
    double? BusyPct, string Engine, DateTime? StartedUtc);
internal sealed record LiveGpuAdapter(string Device, double? DedicatedMb, double? SharedMb,
    double? BusyPct, string Engine, string? Name=null, double? CapacityMb=null);
internal sealed record LiveGpuEngine(string Device, int Index, string Engine, double BusyPct);
internal sealed record LiveGpuSnapshot(DateTime CapturedUtc, bool RatesReady, IReadOnlyList<LiveGpuProcess> Processes,
    IReadOnlyList<LiveGpuAdapter> Adapters, IReadOnlyList<LiveGpuEngine> Engines);

/// <summary>One demand-driven Windows PDH query. Memory counters are gauges. Engine rates
/// need consecutive samples, so a first visit or a return after inactivity is memory-only.</summary>
internal static class LiveGpuAccounting
{
    private static readonly Lock Gate = new();
    private const int CacheMs = 750, StaleMs = 5000;
    private static long _lastTick;
    private static LiveGpuSnapshot? _last;
    private static Query? _query;
    private static List<(string Name, long DedicatedVramBytes, uint VendorId, string Luid)>? _names;
    private static long _labelTick;

    // The WDDM physical index is local to the DXGI LUID. Linked physical adapters
    // can share it. Do not assign a group's full capacity to individual members.
    internal static LiveGpuAdapter NameAdapter(LiveGpuAdapter device, IReadOnlyList<LiveGpuAdapter> all,
        IReadOnlyList<(string Name, long DedicatedVramBytes, uint VendorId, string Luid)> names)
    {
        int separator = device.Device.IndexOf("_phys_",StringComparison.OrdinalIgnoreCase);
        if(separator<=0)return device;
        string luid=device.Device[..separator];
        var matching=names.FirstOrDefault(x=>string.Equals(x.Luid,luid,StringComparison.OrdinalIgnoreCase));
        if(string.IsNullOrWhiteSpace(matching.Name))return device;
        bool linked=all.Count(x=>x.Device.StartsWith(luid+"_phys_",StringComparison.OrdinalIgnoreCase))>1;
        string label=linked?matching.Name+" · "+device.Device[(separator+6)..]:matching.Name;
        return device with {Name=label,CapacityMb=linked || matching.DedicatedVramBytes<=0
            ?null:matching.DedicatedVramBytes/1048576d};
    }
    private static LiveGpuSnapshot Empty(DateTime at) => new(at, false, [], [], []);

    internal static LiveGpuSnapshot Read()
    {
        lock (Gate)
        {
            long tick = Environment.TickCount64;
            DateTime now = DateTime.UtcNow;
            if (_last is not null && tick - _lastTick < CacheMs && now >= _last.CapturedUtc &&
                (now - _last.CapturedUtc).TotalMilliseconds < CacheMs) return _last;
            bool continuous = _last is not null && tick - _lastTick <= StaleMs &&
                now > _last.CapturedUtc && (now - _last.CapturedUtc).TotalMilliseconds <= StaleMs;
            _lastTick = tick;
            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return _last = Empty(now);
            try
            {
                if (!continuous) Reset();
                bool primed = _query is not null;
                _query ??= Query.Open();
                if (_query is not null && _query.Collect(out var counters))
                {
                    var snapshot = Aggregate(counters, now, primed ? _last?.CapturedUtc : null, StartTime);
                    if(_names==null || tick-_labelTick>60000 || !continuous)
                    {
                        _names=NativeGpuTelemetryReader.EnumerateNamedAdapters();
                        _labelTick=tick;
                    }
                    var adapters=snapshot.Adapters;
                    snapshot=snapshot with { Adapters=adapters.Select(a=>NameAdapter(a,adapters,_names)).ToArray() };
                    // A driver may expose only the engine counter. Its first sample
                    // legitimately has no rows. Keep this query for the second sample.
                    if (!primed || snapshot.Adapters.Count > 0) return _last = snapshot;
                }
            }
            catch (Exception) { /* Unavailable WDDM counters must not break the process view. */ }
            Reset();
            return _last = Empty(now);
        }
    }

    private static void Reset()
    {
        _query?.Dispose();
        _query = null;
    }

    private static DateTime? StartTime(int pid)
    {
        if (!SafeProcessHandle.TryOpen(pid, out var handle)) return null;
        using (handle)
        {
            if (!GetProcessTimes(handle, out long started, out _, out _, out _) ||
                started <= 0 || handle.TryWaitForExit(TimeSpan.Zero, out _)) return null;
            return DateTime.FromFileTimeUtc(started);
        }
    }

    internal enum Metric { AdapterDedicated, AdapterShared, ProcessDedicated, ProcessShared, EngineBusy }
    internal readonly record struct Sample(Metric Kind, string Instance, double Value);
    private sealed class Usage
    {
        internal double? Dedicated, Shared, Busy;
        internal string Engine = "";

        internal void Memory(bool dedicated, double bytes)
        {
            // Duplicate instance names must not count the same allocation twice.
            double mb = bytes / 1048576d;
            if (dedicated) Dedicated = Math.Max(Dedicated ?? 0, mb);
            else Shared = Math.Max(Shared ?? 0, mb);
        }

        internal void Observe(double busy, string engine)
        {
            if (Busy is null || busy > Busy || (busy == Busy && string.CompareOrdinal(engine, Engine) < 0))
            {
                Busy = busy;
                Engine = busy > 0 ? engine : "";
            }
        }
    }

    internal static LiveGpuSnapshot Aggregate(IEnumerable<Sample> samples, DateTime at, DateTime? previous,
        Func<int, DateTime?> getStart)
    {
        // Windows counts shared surfaces in each participating process. Only the adapter
        // counters are authoritative for card-wide memory, even if a gauge is unavailable.
        var adapters = new Dictionary<string, Usage>();
        var processes = new Dictionary<(int Pid, string Device), Usage>();
        var rates = new Dictionary<(int Pid, string Device, int Index), (string Name, double Percent)>();
        bool warm = previous.HasValue && at > previous.Value && (at - previous.Value).TotalMilliseconds <= StaleMs;
        foreach (var sample in samples)
        {
            if (!double.IsFinite(sample.Value) || sample.Value < 0 ||
                !TryParse(sample.Instance, out int pid, out string device, out int index, out string engine)) continue;
            if (sample.Kind == Metric.EngineBusy)
            {
                if (pid <= 0 || index < 0 || !warm) continue;
                var key = (pid, device, index);
                double busy = Math.Min(100d, sample.Value);
                if (!rates.TryGetValue(key, out var old) || busy > old.Percent)
                    rates[key] = (engine, busy);
                continue;
            }
            if (index >= 0) continue;
            bool process = sample.Kind is Metric.ProcessDedicated or Metric.ProcessShared;
            if (process != (pid > 0)) continue;
            var adapter = UsageFor(adapters, device);
            var target = process ? UsageFor(processes, (pid, device)) : adapter;
            target.Memory(sample.Kind is Metric.AdapterDedicated or Metric.ProcessDedicated, sample.Value);
        }

        // Sum PID slices of the same physical engine, then select the busiest engine.
        // Independent 3D/copy/decode engines can run in parallel and must never be added.
        var totals = new Dictionary<(string Device, int Index), (string Name, double Percent)>();
        foreach (var ((pid, device, index), (engine, percent)) in rates)
        {
            var key = (device, index);
            totals.TryGetValue(key, out var total);
            totals[key] = (engine, Math.Min(100d, total.Percent + percent));
            UsageFor(processes, (pid, device)).Observe(percent, engine);
        }
        var engines = new List<LiveGpuEngine>(totals.Count);
        foreach (var ((device, index), (engine, percent)) in totals)
        {
            UsageFor(adapters, device).Observe(percent, engine);
            engines.Add(new(device, index, engine, percent));
        }
        var starts = new Dictionary<int, DateTime?>();
        var rows = new List<LiveGpuProcess>(processes.Count);
        foreach (var ((pid, device), data) in processes)
        {
            if (!starts.TryGetValue(pid, out var started))
            {
                try { started = getStart(pid); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException
                    or System.ComponentModel.Win32Exception or ArgumentException) { started = null; }
                starts[pid] = started;
            }
            // Counter instances can briefly outlive a process. Do not assign an exited
            // process's rates to another process that reused its PID in this interval.
            if (started is null || started > at) continue;
            bool sameLifetime = warm && started <= previous;
            rows.Add(new(pid, device, data.Dedicated, data.Shared, sameLifetime ? data.Busy : null,
                sameLifetime ? data.Engine : "", started));
        }
        return new(at, engines.Count > 0, rows.AsReadOnly(),
            adapters.Select(a => new LiveGpuAdapter(a.Key, a.Value.Dedicated, a.Value.Shared,
                a.Value.Busy, a.Value.Engine)).ToArray(), engines.AsReadOnly());

        static Usage UsageFor<T>(Dictionary<T, Usage> map, T key) where T : notnull
        {
            if (!map.TryGetValue(key, out var data)) map[key] = data = new Usage();
            return data;
        }
    }

    internal static bool TryParse(ReadOnlySpan<char> text, out int pid, out string device, out int index, out string engine)
    {
        pid = 0;
        device = engine = "";
        index = -1;
        if (text.Length is 0 or > 512) return false;
        int suffix = text.LastIndexOf('#');
        if (suffix >= 0 && Number(text[(suffix + 1)..], out _)) text = text[..suffix];
        if (text.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
        {
            text = text[4..];
            int separator = text.IndexOf('_');
            if (separator <= 0 || !Number(text[..separator], out pid) || pid <= 0) return false;
            text = text[(separator + 1)..];
        }
        // LUID contains two 32-bit hex words. Keep the physical adapter number too.
        if (text.Length < 33 || !text.StartsWith("luid_0x", StringComparison.OrdinalIgnoreCase) ||
            !text[15..].StartsWith("_0x", StringComparison.OrdinalIgnoreCase) ||
            !text[26..].StartsWith("_phys_", StringComparison.OrdinalIgnoreCase) ||
            !uint.TryParse(text.Slice(7, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ||
            !uint.TryParse(text.Slice(18, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
            return false;
        int split = text.IndexOf("_eng_", StringComparison.OrdinalIgnoreCase);
        var adapter = split < 0 ? text : text[..split];
        if (adapter.Length <= 32 || !Number(adapter[32..], out _)) return false;
        device = adapter.ToString().ToLowerInvariant();
        if (split < 0) return true;
        text = text[(split + 5)..];
        int type = text.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (pid <= 0 || type <= 0 || !Number(text[..type], out index)) return false;
        engine = text[(type + 9)..].Trim().ToString();
        return engine.Length != 0;

        static bool Number(ReadOnlySpan<char> s, out int value) =>
            int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private sealed class Query : SafeHandleZeroOrMinusOneIsInvalid
    {
        private Query(IntPtr query) : base(true) => SetHandle(query);
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
        private readonly List<(Metric Kind, IntPtr Counter)> _counters = [];

        internal static Query? Open()
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out var handle) != 0 || handle == IntPtr.Zero) return null;
            var query = new Query(handle);
            try
            {
                query.Add(Metric.AdapterDedicated, @"\GPU Adapter Memory(*)\Dedicated Usage");
                query.Add(Metric.AdapterShared, @"\GPU Adapter Memory(*)\Shared Usage");
                query.Add(Metric.ProcessDedicated, @"\GPU Process Memory(*)\Dedicated Usage");
                query.Add(Metric.ProcessShared, @"\GPU Process Memory(*)\Shared Usage");
                query.Add(Metric.EngineBusy, @"\GPU Engine(*)\Utilization Percentage");
                if (query._counters.Count != 0) return query;
            }
            catch { query.Dispose(); throw; }
            query.Dispose();
            return null;
        }

        private void Add(Metric kind, string path)
        {
            if (PdhAddEnglishCounterW(this, path, IntPtr.Zero, out var counter) == 0 && counter != IntPtr.Zero)
                _counters.Add((kind, counter));
        }

        internal bool Collect(out List<Sample> values)
        {
            values = [];
            if (PdhCollectQueryData(this) != 0) return false;
            foreach (var (kind, counter) in _counters) ReadArray(counter, kind, values);
            return true;
        }
    }

    private static void ReadArray(IntPtr counter, Metric kind, List<Sample> values)
    {
        const uint MoreData = 0x800007d2, DoubleNoCap = 0x200 | 0x8000;
        const int MaxBytes = 8 * 1024 * 1024;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint size = 0;
            if (PdhGetFormattedCounterArrayW(counter, DoubleNoCap, ref size, out _, IntPtr.Zero) != MoreData ||
                size is 0 or > MaxBytes) return;
            int capacity = (int)size;
            var buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                uint status = PdhGetFormattedCounterArrayW(counter, DoubleNoCap, ref size, out uint count, buffer);
                if (status == MoreData) continue; // Re-query size from zero if the instance set changed.
                int stride = Marshal.SizeOf<CounterItem>();
                if (status != 0 || count > 65536 || count > capacity / stride) return;
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + i * stride);
                    if (item.Status is not (0 or 1) || item.Name == IntPtr.Zero) continue;
                    string? name = Marshal.PtrToStringUni(item.Name);
                    if (!string.IsNullOrEmpty(name)) values.Add(new(kind, name, item.Value));
                }
                return;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem { public IntPtr Name; public uint Status; public double Value; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long started, out long exited, out long kernel, out long user);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(Query query, string path, IntPtr user, out IntPtr counter);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(Query query);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bytes, out uint count, IntPtr buffer);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
