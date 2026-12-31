using System.Buffers.Binary;

namespace UltimateControlCenter.Services;

// Spot checks of required index data only. Absence of an optional index is fine.
// A short read, an unknown layout or an out-of-header SeekHead is inconclusive.
internal static class MediaIndex
{
    internal static string? Check(Stream stream, ReadOnlySpan<byte> header, CancellationToken ct)
    {
        if (header.Length < 12) return null;
        if (header.StartsWith("RIFF"u8) && header[8..].StartsWith("AVI "u8))
            return BlankAviIndex(stream, header, ct) ? "empty AVI index" : null;
        if (!header.StartsWith((ReadOnlySpan<byte>)[0x1a, 0x45, 0xdf, 0xa3])) return null;
        var pos = CuePosition(header, stream.Length);
        if (pos is not long offset || offset > stream.Length - 64) return null;
        ct.ThrowIfCancellationRequested();
        stream.Position = offset;
        Span<byte> data = stackalloc byte[64];
        return stream.ReadAtLeast(data, data.Length, false) == data.Length && !data.ContainsAnyExcept((byte)0)
            ? "empty Matroska cues" : null;
    }

    private static bool BlankAviIndex(Stream stream, ReadOnlySpan<byte> header, CancellationToken ct)
    {
        long end = Math.Min(stream.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
        long at = 12;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> data = stackalloc byte[4096];
        for (int n = 0; n < 256 && at <= end - 8; n++)
        {
            ct.ThrowIfCancellationRequested();
            stream.Position = at;
            if (stream.ReadAtLeast(chunk, 8, false) != 8) return false;
            long length = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            at += 8;
            if (length > end - at) return false;
            if (chunk.StartsWith("idx1"u8))
            {
                if (length < data.Length || length % 16 != 0) return false;
                long last = -data.Length;
                for (int i = 0; i <= 8; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    long offset = (length - data.Length) * i / 8 / 16 * 16;
                    if (offset - last < data.Length) continue;
                    last = offset;
                    stream.Position = at + offset;
                    if (stream.ReadAtLeast(data, data.Length, false) != data.Length) return false;
                    if (!data.ContainsAnyExcept((byte)0)) return true;
                }
                return false;
            }
            at += length + (length & 1);
        }
        return false;
    }

    private static bool Vint(ReadOnlySpan<byte> data, ref int index, bool id, out long value)
    {
        value = 0;
        if (index >= data.Length || data[index] == 0) return false;
        int first = data[index], marker = 0x80, size = 1;
        while ((first & marker) == 0) { marker >>= 1; size++; }
        if (size > (id ? 4 : 8) || size > data.Length - index) return false;
        value = id ? first : first ^ marker;
        index++;
        for (int i = 1; i < size; i++) value = (value << 8) | data[index++];
        if (!id && value == (1L << (7 * size)) - 1) value = -1;
        return true;
    }

    private readonly record struct Element(long Id, int Start, long End);
    private static List<Element> Boxes(ReadOnlySpan<byte> header, int start, long stop)
    {
        var elements = new List<Element>();
        for (int i = 0; i < 256 && start < stop && start < header.Length; i++)
        {
            if (!Vint(header, ref start, true, out long id) || !Vint(header, ref start, false, out long size)) break;
            if (start > stop || size > stop - start || (size < 0 && id != 0x18538067)) break;
            long end = size < 0 ? stop : start + size;
            elements.Add(new(id, start, end));
            if (end >= header.Length) break;
            start = (int)end;
        }
        return elements;
    }

    internal static long? CuePosition(ReadOnlySpan<byte> data, long length)
    {
        foreach (var segment in Boxes(data, 0, length))
        {
            if (segment.Id != 0x18538067) continue;
            foreach (var head in Boxes(data, segment.Start, segment.End))
            {
                if (head.Id != 0x114d9b74) continue;
                foreach (var seek in Boxes(data, head.Start, head.End))
                {
                    if (seek.Id != 0x4dbb) continue;
                    ulong? dest = null, pos = null;
                    foreach (var field in Boxes(data, seek.Start, seek.End))
                    {
                        if (field.End > data.Length || field.End - field.Start is < 1 or > 8) continue;
                        ulong value = 0;
                        for (int i = field.Start; i < field.End; i++) value = (value << 8) | data[i];
                        if (field.Id == 0x53ab) dest = value;
                        if (field.Id == 0x53ac) pos = value;
                    }
                    if (dest == 0x1c53bb6b && pos.HasValue && segment.End - segment.Start >= 4 &&
                        pos.Value <= (ulong)(segment.End - segment.Start - 4))
                        return segment.Start + (long)pos.Value;
                }
            }
        }
        return null;
    }
}
