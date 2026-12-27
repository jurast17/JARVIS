using System.Text;

namespace JARVIS.Core;

public enum QrEccLevel
{
    L = 0,
    M = 1,
}

public sealed record QrMatrix(int Size, bool[,] Modules)
{
    public bool Get(int row, int col) =>
        (uint)row < (uint)Size && (uint)col < (uint)Size && Modules[row, col];
}

/// <summary>
/// Pure zero-NuGet ISO/IEC 18004 QR Code encoder supporting Byte mode Versions 1–10
/// (ECC Levels L &amp; M, GF(256) Reed-Solomon multi-block interleaving, finder/alignment/timing/
/// format/version patterns, and ISO 4-rule optimal mask penalty selection).
/// </summary>
public static class QrCodeEncoder
{
    private readonly record struct VersionSpec(
        int Version,
        int EcPerBlock,
        int G1Blocks,
        int G1Data,
        int G2Blocks,
        int G2Data)
    {
        public int TotalDataCodewords => G1Blocks * G1Data + G2Blocks * G2Data;
        public int TotalBlocks => G1Blocks + G2Blocks;
    }

    // ISO/IEC 18004 Table 9 — ECC Level L (Versions 1..10)
    private static readonly VersionSpec[] SpecsL =
    {
        new(1,  7, 1,  19, 0,  0),
        new(2, 10, 1,  34, 0,  0),
        new(3, 15, 1,  55, 0,  0),
        new(4, 20, 1,  80, 0,  0),
        new(5, 26, 1, 108, 0,  0),
        new(6, 18, 2,  68, 0,  0),
        new(7, 20, 2,  78, 0,  0),
        new(8, 24, 2,  97, 0,  0),
        new(9, 30, 2, 116, 0,  0),
        new(10, 18, 2, 68, 2, 69),
    };

    // ISO/IEC 18004 Table 9 — ECC Level M (Versions 1..10)
    private static readonly VersionSpec[] SpecsM =
    {
        new(1, 10, 1, 16, 0,  0),
        new(2, 16, 1, 28, 0,  0),
        new(3, 26, 1, 44, 0,  0),
        new(4, 18, 2, 32, 0,  0),
        new(5, 24, 2, 43, 0,  0),
        new(6, 16, 4, 27, 0,  0),
        new(7, 18, 4, 31, 0,  0),
        new(8, 22, 2, 38, 2, 39),
        new(9, 22, 3, 36, 2, 37),
        new(10, 26, 4, 43, 1, 44),
    };

    // ISO/IEC 18004 Annex E Table E.1 — Alignment center coordinates (Versions 1..10)
    private static readonly int[][] AlignmentCoords =
    {
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
    };

    private static readonly byte[] GfExp = BuildGfExp();
    private static readonly byte[] GfLog = BuildGfLog(GfExp);

    public static QrMatrix Encode(string text, QrEccLevel ecc = QrEccLevel.M)
    {
        var payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
        var specs = ecc == QrEccLevel.L ? SpecsL : SpecsM;
        var spec = SelectVersion(payload.Length, specs, ecc);

        var dataCodewords = BuildDataCodewords(payload, spec);
        var streamCodewords = InterleaveWithEcc(dataCodewords, spec);

        int size = 17 + 4 * spec.Version;
        var baseModules = new bool[size, size];
        var isFunction = new bool[size, size];

        PlaceFunctionPatterns(baseModules, isFunction, spec.Version, size);
        PlaceDataBits(baseModules, isFunction, streamCodewords, size);

        int bestPenalty = int.MaxValue;
        bool[,]? bestModules = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = ApplyMask(baseModules, isFunction, size, mask);
            WriteFormatBits(candidate, ecc, mask, size);
            int penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestModules = candidate;
            }
        }

        return new QrMatrix(size, bestModules!);
    }

    private static VersionSpec SelectVersion(int byteCount, VersionSpec[] specs, QrEccLevel ecc)
    {
        foreach (var spec in specs)
        {
            int countBits = spec.Version <= 9 ? 8 : 16;
            int totalBitsNeeded = 4 + countBits + byteCount * 8;
            if (totalBitsNeeded <= spec.TotalDataCodewords * 8)
                return spec;
        }
        int maxBytes = (specs[^1].TotalDataCodewords * 8 - 20) / 8;
        throw new ArgumentException($"QR payload ({byteCount} UTF-8 bytes) exceeds Version 10 capacity ({maxBytes} bytes) for ECC {ecc}.");
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        int capacityBits = spec.TotalDataCodewords * 8;
        var bits = new List<bool>(capacityBits);

        void AppendBits(int value, int bitCount)
        {
            for (int i = bitCount - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }

        // Mode indicator: Byte mode = 0100
        AppendBits(0b0100, 4);
        // Character count indicator: 8 bits for V1-9, 16 bits for V10
        AppendBits(payload.Length, spec.Version <= 9 ? 8 : 16);
        foreach (var b in payload)
            AppendBits(b, 8);

        // Terminator (up to 4 zero bits)
        int term = Math.Min(4, capacityBits - bits.Count);
        for (int i = 0; i < term; i++) bits.Add(false);

        // Pad to byte boundary
        while ((bits.Count & 7) != 0) bits.Add(false);

        var codewords = new byte[spec.TotalDataCodewords];
        int byteIdx = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            int val = 0;
            for (int b = 0; b < 8; b++)
                val = (val << 1) | (bits[i + b] ? 1 : 0);
            codewords[byteIdx++] = (byte)val;
        }

        // Pad codewords: alternating 0xEC, 0x11
        bool padToggle = true;
        while (byteIdx < codewords.Length)
        {
            codewords[byteIdx++] = padToggle ? (byte)0xEC : (byte)0x11;
            padToggle = !padToggle;
        }

        return codewords;
    }

    private static byte[] InterleaveWithEcc(byte[] data, VersionSpec spec)
    {
        var dataBlocks = new byte[spec.TotalBlocks][];
        var ecBlocks = new byte[spec.TotalBlocks][];
        var gen = BuildRsGenerator(spec.EcPerBlock);

        int offset = 0;
        int blockIdx = 0;
        for (int i = 0; i < spec.G1Blocks; i++, blockIdx++)
        {
            var blk = new byte[spec.G1Data];
            Array.Copy(data, offset, blk, 0, spec.G1Data);
            offset += spec.G1Data;
            dataBlocks[blockIdx] = blk;
            ecBlocks[blockIdx] = ComputeRsEcc(blk, gen, spec.EcPerBlock);
        }
        for (int i = 0; i < spec.G2Blocks; i++, blockIdx++)
        {
            var blk = new byte[spec.G2Data];
            Array.Copy(data, offset, blk, 0, spec.G2Data);
            offset += spec.G2Data;
            dataBlocks[blockIdx] = blk;
            ecBlocks[blockIdx] = ComputeRsEcc(blk, gen, spec.EcPerBlock);
        }

        int totalOut = spec.TotalDataCodewords + spec.TotalBlocks * spec.EcPerBlock;
        var result = new byte[totalOut];
        int pos = 0;

        int maxDataLen = Math.Max(spec.G1Data, spec.G2Data);
        for (int c = 0; c < maxDataLen; c++)
        {
            for (int b = 0; b < dataBlocks.Length; b++)
            {
                if (c < dataBlocks[b].Length)
                    result[pos++] = dataBlocks[b][c];
            }
        }
        for (int c = 0; c < spec.EcPerBlock; c++)
        {
            for (int b = 0; b < ecBlocks.Length; b++)
                result[pos++] = ecBlocks[b][c];
        }

        return result;
    }

    private static void PlaceFunctionPatterns(bool[,] m, bool[,] fn, int version, int size)
    {
        void SetFn(int r, int c, bool dark)
        {
            m[r, c] = dark;
            fn[r, c] = true;
        }

        // Finder patterns (7x7) + 1-module quiet separator
        void DrawFinder(int top, int left)
        {
            for (int dr = -1; dr <= 7; dr++)
            {
                int r = top + dr;
                if ((uint)r >= (uint)size) continue;
                for (int dc = -1; dc <= 7; dc++)
                {
                    int c = left + dc;
                    if ((uint)c >= (uint)size) continue;
                    bool inOuter = dr is >= 0 and <= 6 && dc is >= 0 and <= 6;
                    bool dark = inOuter && (
                        dr is 0 or 6 || dc is 0 or 6 || (dr is >= 2 and <= 4 && dc is >= 2 and <= 4));
                    SetFn(r, c, dark);
                }
            }
        }

        DrawFinder(0, 0);
        DrawFinder(0, size - 7);
        DrawFinder(size - 7, 0);

        // Timing patterns
        for (int i = 8; i < size - 8; i++)
        {
            bool dark = (i & 1) == 0;
            SetFn(6, i, dark);
            SetFn(i, 6, dark);
        }

        // Alignment patterns (Versions 2..10)
        var coords = AlignmentCoords[version - 1];
        for (int ai = 0; ai < coords.Length; ai++)
        {
            for (int aj = 0; aj < coords.Length; aj++)
            {
                if ((ai == 0 && aj == 0)
                    || (ai == 0 && aj == coords.Length - 1)
                    || (ai == coords.Length - 1 && aj == 0))
                    continue;

                int cr = coords[ai], cc = coords[aj];
                for (int dr = -2; dr <= 2; dr++)
                {
                    for (int dc = -2; dc <= 2; dc++)
                    {
                        bool dark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                        SetFn(cr + dr, cc + dc, dark);
                    }
                }
            }
        }

        // Reserve format info areas + fixed dark module
        for (int i = 0; i < 9; i++)
        {
            if (i != 6) { fn[8, i] = true; fn[i, 8] = true; }
        }
        for (int i = 0; i < 8; i++)
        {
            fn[8, size - 1 - i] = true;
            fn[size - 1 - i, 8] = true;
        }
        SetFn(size - 8, 8, true);

        // Version information (Versions 7..10, BCH(18,6) poly 0x1F25)
        if (version >= 7)
        {
            int v = version << 12;
            for (int bit = 17; bit >= 12; bit--)
            {
                if (((v >> bit) & 1) != 0)
                    v ^= 0x1F25 << (bit - 12);
            }
            int vBits = (version << 12) | v;
            for (int i = 0; i < 18; i++)
            {
                bool dark = ((vBits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFn(a, b, dark);
                SetFn(b, a, dark);
            }
        }
    }

    private static void PlaceDataBits(bool[,] m, bool[,] fn, byte[] codewords, int size)
    {
        int totalBits = codewords.Length * 8;
        int bitIdx = 0;
        bool upward = true;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int step = 0; step < size; step++)
            {
                int row = upward ? (size - 1 - step) : step;
                for (int dx = 0; dx < 2; dx++)
                {
                    int col = right - dx;
                    if (fn[row, col]) continue;
                    bool bit = false;
                    if (bitIdx < totalBits)
                    {
                        bit = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                    m[row, col] = bit;
                }
            }
            upward = !upward;
        }
    }

    private static bool[,] ApplyMask(bool[,] source, bool[,] fn, int size, int mask)
    {
        var result = new bool[size, size];
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                bool invert = !fn[r, c] && mask switch
                {
                    0 => ((r + c) & 1) == 0,
                    1 => (r & 1) == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => (((r / 2) + (c / 3)) & 1) == 0,
                    5 => ((r * c) & 1) + ((r * c) % 3) == 0,
                    6 => ((((r * c) & 1) + ((r * c) % 3)) & 1) == 0,
                    _ => ((((r + c) & 1) + ((r * c) % 3)) & 1) == 0,
                };
                result[r, c] = source[r, c] ^ invert;
            }
        }
        return result;
    }

    private static void WriteFormatBits(bool[,] m, QrEccLevel ecc, int mask, int size)
    {
        int eccIndicator = ecc == QrEccLevel.L ? 0b01 : 0b00;
        int data = (eccIndicator << 3) | (mask & 7);
        int rem = data << 10;
        for (int bit = 14; bit >= 10; bit--)
        {
            if (((rem >> bit) & 1) != 0)
                rem ^= 0x537 << (bit - 10);
        }
        int fmt = ((data << 10) | rem) ^ 0x5412;

        // Copy 1 (around top-left finder)
        for (int i = 0; i <= 5; i++) m[i, 8] = ((fmt >> i) & 1) != 0;
        m[7, 8] = ((fmt >> 6) & 1) != 0;
        m[8, 8] = ((fmt >> 7) & 1) != 0;
        m[8, 7] = ((fmt >> 8) & 1) != 0;
        for (int i = 9; i <= 14; i++) m[8, 14 - i] = ((fmt >> i) & 1) != 0;

        // Copy 2 (below top-right & right of bottom-left)
        for (int i = 0; i <= 7; i++) m[8, size - 1 - i] = ((fmt >> i) & 1) != 0;
        for (int i = 8; i <= 14; i++) m[size - 15 + i, 8] = ((fmt >> i) & 1) != 0;
        m[size - 8, 8] = true;
    }

    private static int ComputePenalty(bool[,] m, int size)
    {
        int penalty = 0;

        // Rule N1 + N3 on rows & columns
        for (int r = 0; r < size; r++)
        {
            penalty += ScoreLineRunsAndFinder(size, i => m[r, i]);
            penalty += ScoreLineRunsAndFinder(size, i => m[i, r]);
        }

        // Rule N2: 2x2 same-color blocks
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool b = m[r, c];
                if (b == m[r, c + 1] && b == m[r + 1, c] && b == m[r + 1, c + 1])
                    penalty += 3;
            }
        }

        // Rule N4: dark ratio balance
        int dark = 0;
        for (int r = 0; r < size; r++)
            for (int c = 0; c < size; c++)
                if (m[r, c]) dark++;

        int total = size * size;
        int k = Math.Abs(dark * 20 - total * 10) / total;
        penalty += k * 10;

        return penalty;
    }

    private static int ScoreLineRunsAndFinder(int size, Func<int, bool> at)
    {
        int score = 0;
        bool prev = at(0);
        int run = 1;
        int window = prev ? 1 : 0;

        for (int i = 1; i < size; i++)
        {
            bool cur = at(i);
            if (cur == prev)
            {
                run++;
            }
            else
            {
                if (run >= 5) score += 3 + (run - 5);
                prev = cur;
                run = 1;
            }

            window = ((window << 1) | (cur ? 1 : 0)) & 0x7FF;
            if (i >= 10 && (window == 0b10111010000 || window == 0b00001011101))
                score += 40;
        }
        if (run >= 5) score += 3 + (run - 5);
        return score;
    }

    private static byte[] BuildGfExp()
    {
        var exp = new byte[512];
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            exp[i] = (byte)x;
            x <<= 1;
            if (x >= 256) x ^= 0x11D;
        }
        for (int i = 255; i < 512; i++) exp[i] = exp[i - 255];
        return exp;
    }

    private static byte[] BuildGfLog(byte[] exp)
    {
        var log = new byte[256];
        for (int i = 0; i < 255; i++) log[exp[i]] = (byte)i;
        return log;
    }

    private static byte GfMul(byte a, byte b) =>
        a == 0 || b == 0 ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static byte[] BuildRsGenerator(int ecCount)
    {
        var gen = new byte[ecCount + 1];
        gen[0] = 1;
        for (int i = 0; i < ecCount; i++)
        {
            byte root = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
                gen[j] = (byte)(gen[j] ^ GfMul(gen[j - 1], root));
        }
        return gen;
    }

    private static byte[] ComputeRsEcc(byte[] data, byte[] gen, int ecCount)
    {
        var rem = new byte[ecCount];
        foreach (var b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecCount - 1);
            rem[ecCount - 1] = 0;
            if (factor != 0)
            {
                for (int j = 0; j < ecCount; j++)
                    rem[j] ^= GfMul(gen[j + 1], factor);
            }
        }
        return rem;
    }
}
