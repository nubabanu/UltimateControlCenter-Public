using System.Collections.Concurrent;
using System.Diagnostics;

namespace UltimateControlCenter.Services;

/// <summary>First observed milestones in this process only. Missing phases stay absent.</summary>
internal static class StartupTimeline
{
    private static readonly long Epoch = Stopwatch.GetTimestamp();
    private static readonly TimeSpan InitialAge = ProcessAge();
    private static readonly ConcurrentDictionary<string,long> Stages = new(StringComparer.Ordinal);

    private static TimeSpan ProcessAge()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            var age = DateTime.UtcNow - process.StartTime.ToUniversalTime();
            return age > TimeSpan.Zero ? age : TimeSpan.Zero;
        }
        catch { return TimeSpan.Zero; }
    }

    internal static TimeSpan Elapsed => InitialAge + Stopwatch.GetElapsedTime(Epoch);
    internal static void Mark(string phase) => Stages.TryAdd(phase, (long)Elapsed.TotalMilliseconds);
    internal static Dictionary<string,long> Snapshot() =>
        Stages.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key).ToDictionary();
}
