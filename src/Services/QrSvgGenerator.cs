using System.Text;

namespace UltimateControlCenter.Services;

/// <summary>
/// Pure-C# ISO/IEC 18004 Byte-mode QR Code SVG generator (Versions 1..6, ECC Level L).
/// Zero external packages, 100% offline, scannable by iOS/Android camera apps.
/// </summary>
public static class QrSvgGenerator
{
    // Capacity in bytes for ECC Level L, Versions 1..6
    private static readonly int[] TotalCodewords = { 0, 26, 44, 70, 100, 134, 172 };
    private static readonly int[] EccCodewords = { 0, 7, 10, 15, 20, 26, 36 };
    private static readonly int[] DataCodewords = { 0, 19, 34, 55, 80, 108, 136 };
    private static readonly int[][] AlignCoords =
    {
        Array.Empty<int>(),
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 }
    };

    public static string GenerateSvg(string text, int cellSize = 6, int quietZone = 3)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        int ver = 1;
        while (ver <= 6 && payload.Length + 2 > DataCodewords[ver]) ver++;
        if (ver > 6) ver = 6;

        int size = ver * 4 + 17;
        bool[,] mod = new bool[size, size];
        bool[,] isFunc = new bool[size, size];

        DrawFinder(mod, isFunc, 0, 0);
        DrawFinder(mod, isFunc, size - 7, 0);
        DrawFinder(mod, isFunc, 0, size - 7);

        // Timing patterns
        for (int i = 8; i < size - 8; i++)
        {
            SetFunc(mod, isFunc, i, 6, i % 2 == 0);
            SetFunc(mod, isFunc, 6, i, i % 2 == 0);
        }

        // Alignment patterns
        int[] ac = AlignCoords[ver];
        foreach (int r in ac)
        {
            foreach (int c in ac)
            {
                if ((r == 6 && c == 6) || (r == 6 && c == size - 7) || (r == size - 7 && c == 6)) continue;
                for (int dy = -2; dy <= 2; dy++)
                    for (int dx = -2; dx <= 2; dx++)
                        SetFunc(mod, isFunc, c + dx, r + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        }

        // Reserve format info & dark module
        for (int i = 0; i <= 8; i++)
        {
            if (i != 6) { isFunc[8, i] = true; isFunc[i, 8] = true; }
        }
        for (int i = 0; i < 8; i++) isFunc[8, size - 1 - i] = true;
        for (int i = 0; i < 7; i++) isFunc[size - 1 - i, 8] = true;
        SetFunc(mod, isFunc, 8, 4 * ver + 9, true);

        // Encode byte-mode bit stream
        int dataCap = DataCodewords[ver];
        var bits = new List<bool>();
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, Math.Min(payload.Length, dataCap - 2), 8);
        for (int i = 0; i < Math.Min(payload.Length, dataCap - 2); i++)
            AppendBits(bits, payload[i], 8);
        AppendBits(bits, 0, Math.Min(4, dataCap * 8 - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);

        byte[] dataBytes = new byte[dataCap];
        int byteIdx = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte b = 0;
            for (int k = 0; k < 8; k++) b = (byte)((b << 1) | (bits[i + k] ? 1 : 0));
            dataBytes[byteIdx++] = b;
        }
        bool togglePad = true;
        while (byteIdx < dataCap)
        {
            dataBytes[byteIdx++] = togglePad ? (byte)0xEC : (byte)0x11;
            togglePad = !togglePad;
        }

        // Compute Reed-Solomon ECC (Versions 1..6 Level L are single-block except v6 which is 2 blocks of 68 data + 18 ecc)
        byte[] allCodewords;
        if (ver == 6)
        {
            byte[] b1 = dataBytes[..68];
            byte[] b2 = dataBytes[68..136];
            byte[] e1 = ComputeRsEcc(b1, 18);
            byte[] e2 = ComputeRsEcc(b2, 18);
            allCodewords = new byte[TotalCodewords[ver]];
            int p = 0;
            for (int i = 0; i < 68; i++) { allCodewords[p++] = b1[i]; allCodewords[p++] = b2[i]; }
            for (int i = 0; i < 18; i++) { allCodewords[p++] = e1[i]; allCodewords[p++] = e2[i]; }
        }
        else
        {
            byte[] ecc = ComputeRsEcc(dataBytes, EccCodewords[ver]);
            allCodewords = new byte[dataBytes.Length + ecc.Length];
            Buffer.BlockCopy(dataBytes, 0, allCodewords, 0, dataBytes.Length);
            Buffer.BlockCopy(ecc, 0, allCodewords, dataBytes.Length, ecc.Length);
        }

        // Place data bits in zig-zag order with Mask 0 ((r + c) % 2 == 0)
        int bitPos = 0;
        int totalBits = allCodewords.Length * 8;
        bool upward = true;
        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < size; vert++)
            {
                int r = upward ? (size - 1 - vert) : vert;
                for (int j = 0; j < 2; j++)
                {
                    int c = right - j;
                    if (isFunc[r, c]) continue;
                    bool bit = false;
                    if (bitPos < totalBits)
                    {
                        bit = ((allCodewords[bitPos >> 3] >> (7 - (bitPos & 7))) & 1) != 0;
                        bitPos++;
                    }
                    bool masked = ((r + c) % 2 == 0) ? !bit : bit;
                    mod[r, c] = masked;
                }
            }
            upward = !upward;
        }

        // Write Format Info for ECC L (01) + Mask 0 (000) => 5-bit data 01000 => 15-bit BCH XOR 0x5412 = 0x77C4
        int fmt = 0x77C4;
        for (int i = 0; i <= 5; i++) mod[8, i] = ((fmt >> (14 - i)) & 1) != 0;
        mod[8, 7] = ((fmt >> 8) & 1) != 0;
        mod[8, 8] = ((fmt >> 7) & 1) != 0;
        mod[7, 8] = ((fmt >> 6) & 1) != 0;
        for (int i = 9; i < 15; i++) mod[14 - i, 8] = ((fmt >> (14 - i)) & 1) != 0;

        for (int i = 0; i < 8; i++) mod[8, size - 1 - i] = ((fmt >> i) & 1) != 0;
        for (int i = 8; i < 15; i++) mod[size - 15 + i, 8] = ((fmt >> i) & 1) != 0;

        // Render compact crisp SVG
        int dim = (size + quietZone * 2) * cellSize;
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {dim} {dim}' width='{dim}' height='{dim}' shape-rendering='crispEdges'>");
        sb.Append($"<rect width='{dim}' height='{dim}' rx='10' fill='#ffffff'/>");
        sb.Append("<path fill='#06080d' d='");
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (!mod[r, c]) continue;
                int x = (c + quietZone) * cellSize;
                int y = (r + quietZone) * cellSize;
                sb.Append($"M{x},{y}h{cellSize}v{cellSize}h-{cellSize}z");
            }
        }
        sb.Append("'/></svg>");
        return sb.ToString();
    }

    private static void SetFunc(bool[,] mod, bool[,] isFunc, int x, int y, bool val)
    {
        if (x < 0 || y < 0 || y >= mod.GetLength(0) || x >= mod.GetLength(1)) return;
        mod[y, x] = val;
        isFunc[y, x] = true;
    }

    private static void DrawFinder(bool[,] mod, bool[,] isFunc, int ox, int oy)
    {
        int size = mod.GetLength(0);
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = ox + dx, y = oy + dy;
                if (x < 0 || y < 0 || x >= size || y >= size) continue;
                bool dark = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6 &&
                    (dx == 0 || dx == 6 || dy == 0 || dy == 6 || (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                SetFunc(mod, isFunc, x, y, dark);
            }
        }
    }

    private static void AppendBits(List<bool> bits, int val, int count)
    {
        for (int i = count - 1; i >= 0; i--)
            bits.Add(((val >> i) & 1) != 0);
    }

    private static byte[] ComputeRsEcc(byte[] data, int eccLen)
    {
        byte[] gen = new byte[eccLen];
        gen[eccLen - 1] = 1;
        byte root = 1;
        for (int i = 0; i < eccLen; i++)
        {
            for (int j = 0; j < eccLen; j++)
            {
                gen[j] = GfMul(gen[j], root);
                if (j + 1 < eccLen) gen[j] ^= gen[j + 1];
            }
            root = GfMul(root, 2);
        }

        byte[] rem = new byte[eccLen];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, eccLen - 1);
            rem[eccLen - 1] = 0;
            for (int j = 0; j < eccLen; j++)
                rem[j] ^= GfMul(gen[j], factor);
        }
        return rem;
    }

    private static byte GfMul(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }
}
