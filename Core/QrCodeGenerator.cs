using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VpsMonitorPro.Core;

/// <summary>
/// Zero-dependency ISO/IEC 18004 QR Code encoder (Byte mode, ECC Level M, Versions 1..10).
/// </summary>
public static class QrCodeGenerator
{
    private readonly record struct VersionSpec(
        int Version,
        int TotalDataCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int[] AlignmentCenters);

    // ISO/IEC 18004 Table 9 (Error Correction Level M, Versions 1..10) + Table E.1 alignment centers.
    private static readonly VersionSpec[] VersionTable =
    [
        new(1,   16, 10, 1, 16, 0,  0, []),
        new(2,   28, 16, 1, 28, 0,  0, [6, 18]),
        new(3,   44, 26, 1, 44, 0,  0, [6, 22]),
        new(4,   64, 18, 2, 32, 0,  0, [6, 26]),
        new(5,   86, 24, 2, 43, 0,  0, [6, 30]),
        new(6,  108, 16, 4, 27, 0,  0, [6, 34]),
        new(7,  124, 18, 4, 31, 0,  0, [6, 22, 38]),
        new(8,  154, 22, 2, 38, 2, 39, [6, 24, 42]),
        new(9,  182, 22, 3, 36, 2, 37, [6, 26, 46]),
        new(10, 216, 26, 4, 43, 1, 44, [6, 28, 50])
    ];

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCodeGenerator()
    {
        int x = 1;
        for (int i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0)
                x ^= 0x11D;
        }

        for (int i = 255; i < 512; i++)
            GfExp[i] = GfExp[i - 255];
    }

    /// <summary>
    /// Encodes UTF-8 text into a QR matrix [row, col] where true denotes a dark module.
    /// </summary>
    public static bool[,] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        byte[] utf8Bytes = Encoding.UTF8.GetBytes(text);
        VersionSpec spec = SelectVersion(utf8Bytes.Length);
        byte[] dataCodewords = BuildDataCodewords(utf8Bytes, spec);
        bool[] finalBits = BuildInterleavedCodewordBits(dataCodewords, spec);

        int size = 17 + 4 * spec.Version;
        var baseMatrix = new bool[size, size];
        var isFunction = new bool[size, size];

        PlaceFunctionPatterns(baseMatrix, isFunction, spec);
        PlaceDataBits(baseMatrix, isFunction, finalBits);

        int bestPenalty = int.MaxValue;
        bool[,]? bestMatrix = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseMatrix.Clone();
            ApplyMask(candidate, isFunction, mask);
            WriteFormatInfo(candidate, mask);
            int penalty = ComputePenaltyScore(candidate);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMatrix = candidate;
            }
        }

        return bestMatrix!;
    }

    /// <summary>
    /// Renders a frozen WPF BitmapSource ready for binding to an Image control.
    /// </summary>
    public static BitmapSource RenderWpfBitmap(
        string text,
        int pixelsPerModule = 6,
        int quietZone = 3,
        Color? darkColor = null,
        Color? lightColor = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pixelsPerModule, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(quietZone);

        bool[,] modules = Encode(text);
        int moduleCount = modules.GetLength(0);
        int totalModules = moduleCount + quietZone * 2;
        int pixelSize = totalModules * pixelsPerModule;
        int stride = pixelSize * 4;

        Color dark = darkColor ?? Colors.Black;
        Color light = lightColor ?? Colors.White;

        byte[] pixels = new byte[pixelSize * stride];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = light.B;
            pixels[i + 1] = light.G;
            pixels[i + 2] = light.R;
            pixels[i + 3] = light.A;
        }

        for (int row = 0; row < moduleCount; row++)
        {
            int yStart = (quietZone + row) * pixelsPerModule;
            for (int col = 0; col < moduleCount; col++)
            {
                if (!modules[row, col]) continue;

                int xStart = (quietZone + col) * pixelsPerModule;
                for (int dy = 0; dy < pixelsPerModule; dy++)
                {
                    int rowOffset = (yStart + dy) * stride + xStart * 4;
                    for (int dx = 0; dx < pixelsPerModule; dx++)
                    {
                        int p = rowOffset + dx * 4;
                        pixels[p] = dark.B;
                        pixels[p + 1] = dark.G;
                        pixels[p + 2] = dark.R;
                        pixels[p + 3] = dark.A;
                    }
                }
            }
        }

        var bitmap = new WriteableBitmap(pixelSize, pixelSize, 96, 96, PixelFormats.Bgra32, null);
        bitmap.WritePixels(new Int32Rect(0, 0, pixelSize, pixelSize), pixels, stride, 0);
        bitmap.Freeze();
        return bitmap;
    }

    private static VersionSpec SelectVersion(int payloadByteCount)
    {
        foreach (var spec in VersionTable)
        {
            int charCountBits = spec.Version <= 9 ? 8 : 16;
            int requiredBits = 4 + charCountBits + payloadByteCount * 8;
            if (requiredBits <= spec.TotalDataCodewords * 8)
                return spec;
        }

        throw new ArgumentException(
            $"QR 文本过长（{payloadByteCount} UTF-8 字节），Version 10 Level M 最多支持 213 字节。",
            nameof(payloadByteCount));
    }

    private static byte[] BuildDataCodewords(byte[] payload, VersionSpec spec)
    {
        int totalBits = spec.TotalDataCodewords * 8;
        var bits = new List<bool>(totalBits);

        AppendBits(bits, 0b0100, 4); // Byte mode
        int charCountBits = spec.Version <= 9 ? 8 : 16;
        AppendBits(bits, payload.Length, charCountBits);

        foreach (byte b in payload)
            AppendBits(bits, b, 8);

        int terminatorBits = Math.Min(4, totalBits - bits.Count);
        for (int i = 0; i < terminatorBits; i++)
            bits.Add(false);

        while (bits.Count % 8 != 0)
            bits.Add(false);

        var codewords = new byte[spec.TotalDataCodewords];
        int byteIndex = 0;
        for (int i = 0; i < bits.Count; i += 8)
        {
            byte val = 0;
            for (int b = 0; b < 8; b++)
            {
                if (bits[i + b])
                    val |= (byte)(1 << (7 - b));
            }
            codewords[byteIndex++] = val;
        }

        byte[] padBytes = [0xEC, 0x11];
        int padIdx = 0;
        while (byteIndex < codewords.Length)
        {
            codewords[byteIndex++] = padBytes[padIdx];
            padIdx ^= 1;
        }

        return codewords;
    }

    private static void AppendBits(List<bool> target, int value, int bitCount)
    {
        for (int i = bitCount - 1; i >= 0; i--)
            target.Add(((value >> i) & 1) != 0);
    }

    private static bool[] BuildInterleavedCodewordBits(byte[] dataCodewords, VersionSpec spec)
    {
        int totalBlocks = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[totalBlocks][];
        var ecBlocks = new byte[totalBlocks][];
        byte[] generator = BuildRsGenerator(spec.EcCodewordsPerBlock);

        int offset = 0;
        for (int b = 0; b < totalBlocks; b++)
        {
            int len = b < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
            var block = new byte[len];
            Array.Copy(dataCodewords, offset, block, 0, len);
            offset += len;

            dataBlocks[b] = block;
            ecBlocks[b] = ComputeRsRemainder(block, generator, spec.EcCodewordsPerBlock);
        }

        int maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        var interleaved = new List<byte>(spec.TotalDataCodewords + totalBlocks * spec.EcCodewordsPerBlock);

        for (int i = 0; i < maxDataLen; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
            {
                if (i < dataBlocks[b].Length)
                    interleaved.Add(dataBlocks[b][i]);
            }
        }

        for (int i = 0; i < spec.EcCodewordsPerBlock; i++)
        {
            for (int b = 0; b < totalBlocks; b++)
                interleaved.Add(ecBlocks[b][i]);
        }

        var result = new bool[interleaved.Count * 8];
        for (int i = 0; i < interleaved.Count; i++)
        {
            byte cw = interleaved[i];
            for (int bit = 0; bit < 8; bit++)
                result[i * 8 + bit] = ((cw >> (7 - bit)) & 1) != 0;
        }

        return result;
    }

    private static byte[] BuildRsGenerator(int degree)
    {
        var poly = new byte[degree + 1];
        poly[0] = 1;

        for (int i = 0; i < degree; i++)
        {
            byte root = GfExp[i];
            for (int j = i + 1; j >= 1; j--)
                poly[j] = (byte)(poly[j] ^ GfMultiply(poly[j - 1], root));
        }

        return poly;
    }

    private static byte[] ComputeRsRemainder(byte[] data, byte[] generator, int ecCount)
    {
        var rem = new byte[ecCount];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, ecCount - 1);
            rem[ecCount - 1] = 0;

            if (factor != 0)
            {
                for (int i = 0; i < ecCount; i++)
                    rem[i] ^= GfMultiply(generator[i + 1], factor);
            }
        }

        return rem;
    }

    private static byte GfMultiply(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        return GfExp[GfLog[a] + GfLog[b]];
    }

    private static void PlaceFunctionPatterns(bool[,] matrix, bool[,] isFunction, VersionSpec spec)
    {
        int size = matrix.GetLength(0);

        PlaceFinder(matrix, isFunction, 0, 0);
        PlaceFinder(matrix, isFunction, 0, size - 7);
        PlaceFinder(matrix, isFunction, size - 7, 0);

        foreach (int cr in spec.AlignmentCenters)
        {
            foreach (int cc in spec.AlignmentCenters)
            {
                // Skip the three corners occupied by finder patterns.
                if (isFunction[cr, cc]) continue;
                PlaceAlignment(matrix, isFunction, cr, cc);
            }
        }

        // Timing patterns along row 6 and column 6.
        for (int i = 8; i <= size - 9; i++)
        {
            bool dark = (i & 1) == 0;
            matrix[6, i] = dark;
            isFunction[6, i] = true;
            matrix[i, 6] = dark;
            isFunction[i, 6] = true;
        }

        // Dark module at (4*V + 9, 8) and format info reservations.
        matrix[size - 8, 8] = true;
        isFunction[size - 8, 8] = true;

        for (int i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                isFunction[8, i] = true;
                isFunction[i, 8] = true;
            }
        }
        for (int i = 0; i < 8; i++)
            isFunction[8, size - 1 - i] = true;
        for (int i = 0; i < 7; i++)
            isFunction[size - 1 - i, 8] = true;

        // Version info blocks for Versions 7..10.
        if (spec.Version >= 7)
            WriteVersionInfo(matrix, isFunction, spec.Version);
    }

    private static void PlaceFinder(bool[,] matrix, bool[,] isFunction, int top, int left)
    {
        int size = matrix.GetLength(0);
        for (int dr = -1; dr <= 7; dr++)
        {
            int r = top + dr;
            if ((uint)r >= (uint)size) continue;

            for (int dc = -1; dc <= 7; dc++)
            {
                int c = left + dc;
                if ((uint)c >= (uint)size) continue;

                bool in7x7 = dr is >= 0 and <= 6 && dc is >= 0 and <= 6;
                bool dark = in7x7 && Math.Max(Math.Abs(dr - 3), Math.Abs(dc - 3)) != 2;
                matrix[r, c] = dark;
                isFunction[r, c] = true;
            }
        }
    }

    private static void PlaceAlignment(bool[,] matrix, bool[,] isFunction, int centerRow, int centerCol)
    {
        for (int dr = -2; dr <= 2; dr++)
        {
            for (int dc = -2; dc <= 2; dc++)
            {
                bool dark = Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1;
                matrix[centerRow + dr, centerCol + dc] = dark;
                isFunction[centerRow + dr, centerCol + dc] = true;
            }
        }
    }

    private static void WriteVersionInfo(bool[,] matrix, bool[,] isFunction, int version)
    {
        int size = matrix.GetLength(0);
        int rem = version << 12;
        for (int i = 5; i >= 0; i--)
        {
            if (((rem >> (i + 12)) & 1) != 0)
                rem ^= 0x1F25 << i;
        }
        int verBits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool bit = ((verBits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;

            matrix[b, a] = bit;
            isFunction[b, a] = true;
            matrix[a, b] = bit;
            isFunction[a, b] = true;
        }
    }

    private static void PlaceDataBits(bool[,] matrix, bool[,] isFunction, bool[] bits)
    {
        int size = matrix.GetLength(0);
        int bitIdx = 0;
        bool upward = true;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (int step = 0; step < size; step++)
            {
                int row = upward ? size - 1 - step : step;
                for (int dx = 0; dx < 2; dx++)
                {
                    int col = right - dx;
                    if (isFunction[row, col]) continue;

                    matrix[row, col] = bitIdx < bits.Length && bits[bitIdx];
                    bitIdx++;
                }
            }

            upward = !upward;
        }
    }

    private static void ApplyMask(bool[,] matrix, bool[,] isFunction, int mask)
    {
        int size = matrix.GetLength(0);
        for (int r = 0; r < size; r++)
        {
            for (int c = 0; c < size; c++)
            {
                if (isFunction[r, c]) continue;

                bool invert = mask switch
                {
                    0 => ((r + c) & 1) == 0,
                    1 => (r & 1) == 0,
                    2 => c % 3 == 0,
                    3 => (r + c) % 3 == 0,
                    4 => ((r / 2 + c / 3) & 1) == 0,
                    5 => (r * c) % 2 + (r * c) % 3 == 0,
                    6 => (((r * c) % 2 + (r * c) % 3) & 1) == 0,
                    7 => (((r + c) % 2 + (r * c) % 3) & 1) == 0,
                    _ => false
                };

                if (invert)
                    matrix[r, c] = !matrix[r, c];
            }
        }
    }

    private static void WriteFormatInfo(bool[,] matrix, int mask)
    {
        int size = matrix.GetLength(0);
        // Error Correction Level M is 0b00 in ISO 18004 format information.
        int data = mask & 0x7;
        int rem = data << 10;
        for (int i = 4; i >= 0; i--)
        {
            if (((rem >> (i + 10)) & 1) != 0)
                rem ^= 0x537 << i;
        }
        int formatBits = ((data << 10) | rem) ^ 0x5412;

        for (int i = 0; i < 15; i++)
        {
            bool bit = ((formatBits >> i) & 1) != 0;

            if (i < 6)
                matrix[i, 8] = bit;
            else if (i < 8)
                matrix[i + 1, 8] = bit;
            else
                matrix[size - 15 + i, 8] = bit;

            if (i < 8)
                matrix[8, size - 1 - i] = bit;
            else if (i == 8)
                matrix[8, 7] = bit;
            else
                matrix[8, 14 - i] = bit;
        }
    }

    private static int ComputePenaltyScore(bool[,] matrix)
    {
        int size = matrix.GetLength(0);
        int penalty = 0;
        int darkCount = 0;

        // N1 + N3 horizontal, plus dark module count for N4.
        for (int r = 0; r < size; r++)
        {
            bool runColor = false;
            int runLen = 0;
            int patternBits = 0;

            for (int c = 0; c < size; c++)
            {
                bool cell = matrix[r, c];
                if (cell) darkCount++;

                if (c == 0 || cell != runColor)
                {
                    if (runLen >= 5)
                        penalty += 3 + (runLen - 5);
                    runColor = cell;
                    runLen = 1;
                }
                else
                {
                    runLen++;
                }

                patternBits = ((patternBits << 1) | (cell ? 1 : 0)) & 0x7FF;
                if (c >= 10 && (patternBits == 0b10111010000 || patternBits == 0b00001011101))
                    penalty += 40;
            }

            if (runLen >= 5)
                penalty += 3 + (runLen - 5);
        }

        // N1 + N3 vertical.
        for (int c = 0; c < size; c++)
        {
            bool runColor = false;
            int runLen = 0;
            int patternBits = 0;

            for (int r = 0; r < size; r++)
            {
                bool cell = matrix[r, c];
                if (r == 0 || cell != runColor)
                {
                    if (runLen >= 5)
                        penalty += 3 + (runLen - 5);
                    runColor = cell;
                    runLen = 1;
                }
                else
                {
                    runLen++;
                }

                patternBits = ((patternBits << 1) | (cell ? 1 : 0)) & 0x7FF;
                if (r >= 10 && (patternBits == 0b10111010000 || patternBits == 0b00001011101))
                    penalty += 40;
            }

            if (runLen >= 5)
                penalty += 3 + (runLen - 5);
        }

        // N2: 2x2 blocks of identical color.
        for (int r = 0; r < size - 1; r++)
        {
            for (int c = 0; c < size - 1; c++)
            {
                bool color = matrix[r, c];
                if (matrix[r, c + 1] == color && matrix[r + 1, c] == color && matrix[r + 1, c + 1] == color)
                    penalty += 3;
            }
        }

        // N4: dark ratio deviation from 50% in 5% steps.
        int total = size * size;
        int deviations = Math.Abs(darkCount * 20 - total * 10) / total;
        penalty += deviations * 10;

        return penalty;
    }
}
