using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UltimateControlCenter.Services;

/// <summary>
/// Crash-proof, power-loss-safe atomic JSON persistence store with OS disk buffer flush,
/// per-path concurrency gates, verified .prev backup rotation, SHA-256 integrity digest,
/// and automatic self-healing from 0x00 null-byte or truncated files after sudden resets.
/// </summary>
public static class AtomicJsonStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly ConcurrentDictionary<string, Lock> PathLocks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> AsyncPathGates = new(StringComparer.OrdinalIgnoreCase);

    private static string NormalizeKey(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return path ?? ""; }
    }

    private static Lock GetLock(string path) => PathLocks.GetOrAdd(NormalizeKey(path), _ => new Lock());
    private static SemaphoreSlim GetAsyncGate(string path) => AsyncPathGates.GetOrAdd(NormalizeKey(path), _ => new SemaphoreSlim(1, 1));

    /// <summary>
    /// Returns true if raw file text is empty, contains power-loss null-byte runs (0x00),
    /// or fails strict UTF-8 / JsonDocument structural parsing.
    /// </summary>
    public static bool IsCorruptJsonContent(string? raw, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return !allowEmpty;
        if (raw.IndexOf('\0') >= 0)
            return true;
        try
        {
            using var _ = JsonDocument.Parse(raw);
            return false;
        }
        catch
        {
            return true;
        }
    }

    public static string ComputeSha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static void WriteFlushed(string tmpPath, byte[] payload)
    {
        using var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.WriteThrough);
        stream.Write(payload);
        stream.Flush(flushToDisk: true);
    }

    private static bool TryStagePreviousSnapshot(string path, string stagedPath)
    {
        try
        {
            if (!File.Exists(path)) return false;
            byte[] previous = File.ReadAllBytes(path);
            using var document = JsonDocument.Parse(previous);
            WriteFlushed(stagedPath, previous);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false; // Preserve the last good backup if this snapshot cannot be verified.
        }
    }

    // The per-path gate serializes writers. Readers only wait for the final generation
    // check and renames, never for JSON validation, write-through I/O or a backup copy.
    internal static bool TryWriteSnapshot(string path, string jsonText, Lock publicationGate, Func<bool> isCurrent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (IsCorruptJsonContent(jsonText))
            throw new InvalidOperationException("Refusing to cache an invalid snapshot.");
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        string tmpPath = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        string previousTmp = tmpPath + ".prev.tmp";
        try
        {
            WriteFlushed(tmpPath, Utf8NoBom.GetBytes(jsonText));
            lock (GetLock(fullPath))
            {
                bool rotate = TryStagePreviousSnapshot(fullPath, previousTmp);
                lock (publicationGate)
                {
                    if (!isCurrent()) return false;
                    // Never move the primary out of the way. A failed publication must
                    // leave the startup cache and the previous backup at their original paths.
                    File.Move(tmpPath, fullPath, overwrite: true);
                    if (rotate)
                    {
                        try { File.Move(previousTmp, fullPath + ".prev", overwrite: true); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // A locked backup does not invalidate the new primary.
                        }
                    }
                    return true;
                }
            }
        }
        finally
        {
            try { File.Delete(tmpPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { File.Delete(previousTmp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// Atomically persists JSON text to disk with Flush(flushToDisk: true), rotating the last
    /// verified-good file to "{path}.prev" and writing a "{path}.sha256" integrity sidecar.
    /// </summary>
    public static void WriteText(string path, string jsonText, bool validateBeforeCommit = true, bool writeShaSidecar = false)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentNullException(nameof(path));
        if (jsonText == null) throw new ArgumentNullException(nameof(jsonText));

        if (validateBeforeCommit && IsCorruptJsonContent(jsonText, allowEmpty: false))
            throw new InvalidOperationException($"Refusing to commit invalid JSON payload to '{Path.GetFileName(path)}'.");

        string fullPath = NormalizeKey(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        byte[] payloadBytes = Utf8NoBom.GetBytes(jsonText);

        lock (GetLock(fullPath))
        {
            string tmpPath = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            string prevPath = fullPath + ".prev";
            try
            {
                // 1. Write full payload to unique PID+GUID temp file and flush OS kernel buffers to physical disk
                WriteFlushed(tmpPath, payloadBytes);

                // 2. Rotate existing valid target file to .prev before replacing it
                if (File.Exists(fullPath))
                {
                    try
                    {
                        var fi = new FileInfo(fullPath);
                        if (fi.Length > 1 && IsExistingFileQuickHealthy(fullPath))
                        {
                            File.Copy(fullPath, prevPath, overwrite: true);
                        }
                    }
                    catch { }
                }

                // 3. Atomic NTFS rename onto target
                File.Move(tmpPath, fullPath, overwrite: true);

                if (writeShaSidecar)
                {
                    try
                    {
                        string sha = ComputeSha256Hex(payloadBytes);
                        File.WriteAllText(fullPath + ".sha256", sha, Utf8NoBom);
                    }
                    catch { }
                }
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
        }
    }

    public static void WriteJson<T>(string path, T value, JsonSerializerOptions? options = null, bool writeShaSidecar = false)
    {
        string json = JsonSerializer.Serialize(value, options);
        WriteText(path, json, validateBeforeCommit: true, writeShaSidecar: writeShaSidecar);
    }

    public static async Task WriteJsonAsync<T>(string path, T value, JsonSerializerOptions? options = null, CancellationToken ct = default)
    {
        string fullPath = NormalizeKey(path);
        var gate = GetAsyncGate(fullPath);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            WriteJson(fullPath, value, options);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Shared-read JSON loader with transient IOException retry and automatic .prev recovery
    /// when a file was zeroed out or truncated during an unexpected PC shutdown/reset.
    /// </summary>
    public static string? ReadTextOrRecoverPrev(string path, int retries = 3, int retryDelayMs = 55)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string fullPath = NormalizeKey(path);
        string prevPath = fullPath + ".prev";

        string? mainRaw = TryReadSharedWithRetry(fullPath, retries, retryDelayMs, out bool wasLocked);
        if (wasLocked)
        {
            // Never declare a transiently locked file corrupt; try .prev read-only fallback if available
            string? lockedFallback = TryReadSharedWithRetry(prevPath, 1, 20, out _);
            return !IsCorruptJsonContent(lockedFallback) ? lockedFallback : null;
        }

        if (mainRaw != null && !IsCorruptJsonContent(mainRaw))
            return mainRaw;

        // Primary is missing, 0-byte, 0x00-filled, or truncated -> check .prev backup!
        if (File.Exists(prevPath))
        {
            string? prevRaw = TryReadSharedWithRetry(prevPath, 2, 40, out _);
            if (prevRaw != null && !IsCorruptJsonContent(prevRaw))
            {
                lock (GetLock(fullPath))
                {
                    try
                    {
                        if (File.Exists(fullPath))
                        {
                            string bak = fullPath + $".healed_zeroed_{DateTime.Now:yyyyMMddHHmmss}.bak";
                            try { File.Move(fullPath, bak, overwrite: true); } catch { }
                        }
                        File.Copy(prevPath, fullPath, overwrite: true);
                        SubsystemFaultBus.RecordAutoHeal("App Storage", "AtomicJsonPrevRestore",
                            $"Restored '{Path.GetFileName(fullPath)}' automatically from verified .prev snapshot.");
                    }
                    catch { }
                }
                return prevRaw;
            }
        }

        return null;
    }

    public static T ReadJsonOrDefault<T>(string path, JsonSerializerOptions? options, Func<T> defaultFactory)
    {
        try
        {
            string? raw = ReadTextOrRecoverPrev(path);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var parsed = JsonSerializer.Deserialize<T>(raw, options);
                if (parsed != null) return parsed;
            }
        }
        catch { }
        return defaultFactory();
    }

    /// <summary>
    /// Non-destructive directory health sweep for BIST &amp; Self-Doctor:
    /// - Uses FileShare.ReadWrite | FileShare.Delete and retries transient locks (NEVER quarantines locked files!)
    /// - Auto-restores from .prev when available
    /// - Only moves unrecoverable corrupt JSON to .corrupt_*.bak when autoHeal is true and no .prev exists.
    /// </summary>
    public static (int HealthyCount, List<string> RestoredFromPrev, List<string> QuarantinedCorrupt, List<string> UnhealedCorrupt) InspectAndHealDirectory(
        string directoryPath,
        bool autoHeal)
    {
        int okFiles = 0;
        var restored = new List<string>();
        var quarantined = new List<string>();
        var unhealed = new List<string>();

        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return (0, restored, quarantined, unhealed);

        foreach (var jf in Directory.GetFiles(directoryPath, "*.json"))
        {
            string fileName = Path.GetFileName(jf);
            string? raw = TryReadSharedWithRetry(jf, retries: 3, retryDelayMs: 60, out bool wasLocked);
            if (wasLocked)
            {
                // File is actively open by another thread/writer right now -> count as active/healthy, never quarantine!
                okFiles++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(raw) || !IsCorruptJsonContent(raw, allowEmpty: true))
            {
                // Note: a 0-byte file when a valid .prev exists IS power-loss truncation -> restore .prev!
                if (string.IsNullOrWhiteSpace(raw) && File.Exists(jf + ".prev"))
                {
                    if (autoHeal && TryRestoreFromPrev(jf))
                    {
                        restored.Add(fileName);
                        okFiles++;
                        continue;
                    }
                }
                else
                {
                    okFiles++;
                    continue;
                }
            }

            // Genuinely corrupt JSON content (0x00 nulls or truncated syntax)
            if (autoHeal)
            {
                if (TryRestoreFromPrev(jf))
                {
                    restored.Add(fileName);
                    okFiles++;
                }
                else
                {
                    try
                    {
                        File.Move(jf, jf + $".corrupt_{DateTime.Now:yyyyMMddHHmmss}.bak", overwrite: true);
                        quarantined.Add(fileName);
                        SubsystemFaultBus.RecordAutoHeal("App Storage", "CorruptJsonBackup",
                            $"Quarantined unrecoverable JSON '{fileName}' so clean defaults can regenerate.");
                    }
                    catch
                    {
                        unhealed.Add(fileName);
                    }
                }
            }
            else
            {
                unhealed.Add(fileName);
            }
        }

        // Also sweep stale orphaned *.tmp files older than 10 minutes
        if (autoHeal)
        {
            try
            {
                var cutoff = DateTime.UtcNow.AddMinutes(-10);
                foreach (var tmp in Directory.GetFiles(directoryPath, "*.tmp"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(tmp) < cutoff)
                            File.Delete(tmp);
                    }
                    catch { }
                }
            }
            catch { }
        }

        return (okFiles, restored, quarantined, unhealed);
    }

    private static bool TryRestoreFromPrev(string fullPath)
    {
        string prevPath = fullPath + ".prev";
        if (!File.Exists(prevPath)) return false;
        string? prevRaw = TryReadSharedWithRetry(prevPath, 2, 40, out _);
        if (prevRaw == null || IsCorruptJsonContent(prevRaw)) return false;

        lock (GetLock(fullPath))
        {
            try
            {
                if (File.Exists(fullPath))
                {
                    try { File.Move(fullPath, fullPath + $".corrupt_{DateTime.Now:yyyyMMddHHmmss}.bak", overwrite: true); } catch { }
                }
                File.Copy(prevPath, fullPath, overwrite: true);
                SubsystemFaultBus.RecordAutoHeal("App Storage", "AtomicJsonPrevRestore",
                    $"Restored '{Path.GetFileName(fullPath)}' cleanly from .prev backup.");
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool IsExistingFileQuickHealthy(string fullPath)
    {
        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < 2) return false;
            int sampleLen = (int)Math.Min(fs.Length, 512);
            Span<byte> head = stackalloc byte[sampleLen];
            int n = fs.Read(head);
            for (int i = 0; i < n; i++)
            {
                if (head[i] == 0) return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryReadSharedWithRetry(string fullPath, int retries, int retryDelayMs, out bool wasLocked)
    {
        wasLocked = false;
        if (!File.Exists(fullPath)) return null;

        for (int attempt = 0; attempt <= Math.Max(0, retries); attempt++)
        {
            try
            {
                using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                wasLocked = false;
                return sr.ReadToEnd();
            }
            catch (FileNotFoundException)
            {
                wasLocked = false;
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                wasLocked = false;
                return null;
            }
            catch (IOException)
            {
                wasLocked = true;
                if (attempt < retries)
                    Thread.Sleep(retryDelayMs);
            }
            catch
            {
                wasLocked = false;
                return null;
            }
        }
        return null;
    }
}
