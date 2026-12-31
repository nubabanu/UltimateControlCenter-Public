using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

/// <summary>
/// Lightweight bounded in-memory + disk JSON cache for cloud Discover/Hydra/Music endpoints.
/// Never caches error responses (ok=false), supports ?refresh=1 bypass, and survives app restarts.
/// </summary>
public static class DiscoverResponseCache
{
    private sealed class Entry
    {
        public string Json { get; set; } = "";
        public DateTime SavedUtc { get; set; }
    }

    private const int MaxEntries = 120;
    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly Lock FileLock = new();
    private static bool _loaded;

    private static string CachePath => Path.Combine(ProcessRunner.GameToolsDir, "ControlCenter", "discover-cache.json");

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        lock (FileLock)
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(CachePath)) return;
                var map = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(CachePath));
                if (map == null) return;
                foreach (var kv in map)
                {
                    if (!string.IsNullOrEmpty(kv.Value?.Json))
                        Entries[kv.Key] = kv.Value;
                }
            }
            catch { }
        }
    }

    public static string? GetFreshJson(string key, TimeSpan ttl, bool bypass = false)
    {
        if (bypass) return null;
        EnsureLoaded();
        if (Entries.TryGetValue(key, out var e) && (DateTime.UtcNow - e.SavedUtc) <= ttl)
            return e.Json;
        return null;
    }

    public static string StoreAndSerialize(string key, object value)
    {
        string json = JsonSerializer.Serialize(value);
        EnsureLoaded();
        bool shouldCache = true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("ok", out var okEl) &&
                okEl.ValueKind == JsonValueKind.False)
            {
                shouldCache = false;
            }
        }
        catch { shouldCache = false; }

        if (!shouldCache) return json;

        Entries[key] = new Entry { Json = json, SavedUtc = DateTime.UtcNow };
        if (Entries.Count > MaxEntries)
        {
            var oldest = Entries.OrderBy(kv => kv.Value.SavedUtc).Take(Entries.Count - MaxEntries).Select(kv => kv.Key).ToList();
            foreach (var k in oldest) Entries.TryRemove(k, out _);
        }

        _ = Task.Run(Persist);
        return json;
    }

    private static void Persist()
    {
        lock (FileLock)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                var snap = Entries.ToDictionary(kv => kv.Key, kv => kv.Value);
                string tmp = CachePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snap), new UTF8Encoding(false));
                File.Move(tmp, CachePath, overwrite: true);
            }
            catch { }
        }
    }

    public static void ClearAll()
    {
        EnsureLoaded();
        Entries.Clear();
        lock (FileLock)
        {
            try { if (File.Exists(CachePath)) File.Delete(CachePath); } catch { }
        }
    }

    public static object GetStats()
    {
        EnsureLoaded();
        return new { entries = Entries.Count, maxEntries = MaxEntries, cacheFile = CachePath };
    }
}
