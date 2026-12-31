using System.Buffers;
using System.IO.Compression;
using System.Text;

namespace UltimateControlCenter.Services;

/// <summary>
/// High-throughput .NET 11 native Zstandard (<see cref="ZstandardEncoder"/>, <see cref="ZstandardDecoder"/>,
/// <see cref="ZstandardStream"/>, <see cref="ZstandardDictionary"/>) compression helper with zero-copy
/// <see cref="ReadOnlyMemoryStream"/> wrapping and transparent magic-byte auto-decompression across
/// Zstandard (<c>0x28 B5 2F FD</c>), GZip (<c>0x1F 8B</c>), and raw payloads.
/// </summary>
public static class FastCompressionHelper
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private const int SingleShotMaxBufferBytes = 64 * 1024 * 1024;
    private const int MinDictionaryTrainingSamples = 5;

    public static bool IsZstdPayload(ReadOnlySpan<byte> payload) =>
        payload.Length >= 4
        && payload[0] == 0x28
        && payload[1] == 0xB5
        && payload[2] == 0x2F
        && payload[3] == 0xFD;

    public static bool IsGZipPayload(ReadOnlySpan<byte> payload) =>
        payload.Length >= 2
        && payload[0] == 0x1F
        && payload[1] == 0x8B;

    public static byte[] CompressZstd(ReadOnlySpan<byte> data, int level = 3) =>
        CompressCore(data, dictionary: null, level);

    public static byte[] CompressUtf8(string? content, int level = 3)
    {
        if (string.IsNullOrEmpty(content))
            return CompressZstd(ReadOnlySpan<byte>.Empty, level);

        byte[] utf8 = Utf8NoBom.GetBytes(content);
        return CompressZstd(utf8, level);
    }

    public static ZstandardDictionary? TrainDictionary(
        IEnumerable<ReadOnlyMemory<byte>>? samples,
        int maxDictionarySize = 16384)
    {
        if (samples is null)
            return null;

        var nonEmpty = new List<ReadOnlyMemory<byte>>();
        long totalBytes = 0;
        foreach (ReadOnlyMemory<byte> sample in samples)
        {
            if (sample.IsEmpty)
                continue;
            if (totalBytes + sample.Length > SingleShotMaxBufferBytes)
                break;
            nonEmpty.Add(sample);
            totalBytes += sample.Length;
        }

        if (nonEmpty.Count < MinDictionaryTrainingSamples || totalBytes < 64)
            return null;

        int clampedMaxDictSize = Math.Clamp(maxDictionarySize, 256, 1024 * 1024);
        byte[] concat = ArrayPool<byte>.Shared.Rent((int)totalBytes);
        int[] lengths = new int[nonEmpty.Count];
        try
        {
            int offset = 0;
            for (int i = 0; i < nonEmpty.Count; i++)
            {
                ReadOnlySpan<byte> span = nonEmpty[i].Span;
                span.CopyTo(concat.AsSpan(offset));
                lengths[i] = span.Length;
                offset += span.Length;
            }

            byte[] trainedDictBytes = ZstandardDictionary.Train(
                concat.AsSpan(0, offset),
                lengths,
                clampedMaxDictSize);

            return ZstandardDictionary.Create(trainedDictBytes, ZstandardCompressionOptions.DefaultQuality);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException)
        {
            // Sample corpus too small or too low-entropy for Zstandard dictionary training
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(concat);
        }
    }

    public static byte[] CompressWithDictionary(
        ReadOnlySpan<byte> data,
        ZstandardDictionary? dictionary,
        int level = 3) =>
        CompressCore(data, dictionary, level);

    public static byte[] DecompressWithDictionary(byte[]? payload, ZstandardDictionary? dictionary) =>
        payload is null || payload.Length == 0
            ? Array.Empty<byte>()
            : DecompressWithDictionary((ReadOnlyMemory<byte>)payload, dictionary);

    public static byte[] DecompressWithDictionary(
        ReadOnlyMemory<byte> payload,
        ZstandardDictionary? dictionary)
    {
        if (payload.IsEmpty)
            return Array.Empty<byte>();
        if (dictionary is null)
            return DecompressAuto(payload);

        ReadOnlySpan<byte> span = payload.Span;
        if (!IsZstdPayload(span))
            return DecompressAuto(payload);

        if (TryDecompressSingleShot(span, dictionary, out byte[]? fastResult))
            return fastResult!;

        try
        {
            using var inStream = new ReadOnlyMemoryStream(payload);
            var decOptions = new ZstandardDecompressionOptions { Dictionary = dictionary };
            using var zstdStream = new ZstandardStream(inStream, decOptions, leaveOpen: false);
            using var outMs = new MemoryStream();
            zstdStream.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch (IOException)
        {
            return DecompressAuto(payload);
        }
    }

    public static byte[] DecompressWithDictionary(
        ReadOnlySpan<byte> payload,
        ZstandardDictionary? dictionary)
    {
        if (payload.IsEmpty)
            return Array.Empty<byte>();
        if (dictionary is null || !IsZstdPayload(payload))
            return DecompressAuto(payload);

        if (TryDecompressSingleShot(payload, dictionary, out byte[]? fastResult))
            return fastResult!;

        return DecompressWithDictionary((ReadOnlyMemory<byte>)payload.ToArray(), dictionary);
    }

    public static byte[] DecompressAuto(byte[]? payload) =>
        payload is null || payload.Length == 0
            ? Array.Empty<byte>()
            : DecompressAuto((ReadOnlyMemory<byte>)payload);

    public static byte[] DecompressAuto(ReadOnlyMemory<byte> payload)
    {
        if (payload.IsEmpty)
            return Array.Empty<byte>();

        ReadOnlySpan<byte> span = payload.Span;
        if (IsZstdPayload(span))
        {
            if (TryDecompressSingleShot(span, dictionary: null, out byte[]? fastResult))
                return fastResult!;

            // Zero-copy ReadOnlyMemoryStream fallback for multi-frame / streaming Zstandard frames
            using var inStream = new ReadOnlyMemoryStream(payload);
            using var zstdStream = new ZstandardStream(inStream, CompressionMode.Decompress, leaveOpen: false);
            using var outMs = new MemoryStream();
            zstdStream.CopyTo(outMs);
            return outMs.ToArray();
        }

        if (IsGZipPayload(span))
        {
            using var inStream = new ReadOnlyMemoryStream(payload);
            using var gzStream = new GZipStream(inStream, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            gzStream.CopyTo(outMs);
            return outMs.ToArray();
        }

        return span.ToArray();
    }

    public static byte[] DecompressAuto(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
            return Array.Empty<byte>();

        if (IsZstdPayload(payload))
        {
            if (TryDecompressSingleShot(payload, dictionary: null, out byte[]? fastResult))
                return fastResult!;

            using var inStream = new ReadOnlyMemoryStream(payload.ToArray());
            using var zstdStream = new ZstandardStream(inStream, CompressionMode.Decompress, leaveOpen: false);
            using var outMs = new MemoryStream();
            zstdStream.CopyTo(outMs);
            return outMs.ToArray();
        }

        if (IsGZipPayload(payload))
        {
            using var inStream = new ReadOnlyMemoryStream(payload.ToArray());
            using var gzStream = new GZipStream(inStream, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            gzStream.CopyTo(outMs);
            return outMs.ToArray();
        }

        return payload.ToArray();
    }

    public static string DecompressToUtf8(byte[]? payload) =>
        payload is null || payload.Length == 0
            ? string.Empty
            : DecompressToUtf8((ReadOnlyMemory<byte>)payload);

    public static string DecompressToUtf8(ReadOnlyMemory<byte> payload) =>
        DecodeUtf8StripBom(DecompressAuto(payload));

    public static string DecompressToUtf8(ReadOnlySpan<byte> payload) =>
        DecodeUtf8StripBom(DecompressAuto(payload));

    public static async Task WriteCompressedUtf8Async(
        string path,
        string content,
        int level = 3,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        byte[] compressed = CompressUtf8(content ?? string.Empty, level);
        string tmpPath = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tmpPath, compressed, ct).ConfigureAwait(false);
            File.Move(tmpPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch { }
        }
    }

    public static async Task<string> ReadDecompressedUtf8Async(
        string path,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        byte[] payload = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return DecompressToUtf8((ReadOnlyMemory<byte>)payload);
    }

    private static byte[] CompressCore(
        ReadOnlySpan<byte> data,
        ZstandardDictionary? dictionary,
        int level)
    {
        int clampedQuality = Math.Clamp(
            level,
            ZstandardCompressionOptions.MinQuality,
            ZstandardCompressionOptions.MaxQuality);

        var options = new ZstandardCompressionOptions
        {
            Quality = clampedQuality,
            Dictionary = dictionary,
            AppendChecksum = true
        };

        long maxCompressedLength = ZstandardEncoder.GetMaxCompressedLength(data.Length);
        if (maxCompressedLength > 0 && maxCompressedLength <= SingleShotMaxBufferBytes)
        {
            byte[] rented = ArrayPool<byte>.Shared.Rent((int)maxCompressedLength);
            try
            {
                using var encoder = new ZstandardEncoder(options);
                encoder.SetSourceLength(data.Length);
                OperationStatus status = encoder.Compress(
                    data,
                    rented,
                    out int bytesConsumed,
                    out int bytesWritten,
                    isFinalBlock: true);

                if (status == OperationStatus.Done && bytesConsumed == data.Length)
                    return rented.AsSpan(0, bytesWritten).ToArray();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        using var outMs = new MemoryStream();
        using (var zstdStream = new ZstandardStream(outMs, options, leaveOpen: true))
        {
            zstdStream.SetSourceLength(data.Length);
            zstdStream.Write(data);
        }

        return outMs.ToArray();
    }

    private static bool TryDecompressSingleShot(
        ReadOnlySpan<byte> source,
        ZstandardDictionary? dictionary,
        out byte[]? decompressed)
    {
        decompressed = null;
        if (!ZstandardDecoder.TryGetMaxDecompressedLength(source, out long maxLen)
            || maxLen < 0
            || maxLen > SingleShotMaxBufferBytes)
        {
            return false;
        }

        if (maxLen == 0)
        {
            bool emptyOk = dictionary is null
                ? ZstandardDecoder.TryDecompress(source, Span<byte>.Empty, out _)
                : ZstandardDecoder.TryDecompress(source, Span<byte>.Empty, out _, dictionary);
            if (emptyOk)
            {
                decompressed = Array.Empty<byte>();
                return true;
            }
            return false;
        }

        byte[] destination = new byte[(int)maxLen];
        bool ok = dictionary is null
            ? ZstandardDecoder.TryDecompress(source, destination, out int written)
            : ZstandardDecoder.TryDecompress(source, destination, out written, dictionary);

        if (!ok)
            return false;

        decompressed = written == destination.Length
            ? destination
            : destination.AsSpan(0, written).ToArray();
        return true;
    }

    private static string DecodeUtf8StripBom(byte[] raw)
    {
        if (raw.Length == 0)
            return string.Empty;

        ReadOnlySpan<byte> span = raw;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
            span = span[3..];

        return Encoding.UTF8.GetString(span);
    }
}
