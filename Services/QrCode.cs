using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Astra.Services;

/// <summary>Готовый QR-код: версия, размер и матрица модулей (true — тёмный модуль).</summary>
public sealed class QrMatrix
{
    public int Version { get; init; }
    public int Size => 17 + 4 * Version;
    public int Mask { get; init; }
    public bool[,] Modules { get; init; } = new bool[0, 0];
}

/// <summary>
/// Генератор QR-кодов (модель 2, байтовый режим UTF-8, уровень коррекции M, версии 1–20).
/// Чистая реализация без внешних библиотек: нужна для «Поделиться → QR-код страницы».
/// </summary>
public static class QrCode
{
    // Группы блоков Рида–Соломона для уровня M: (количество блоков, всего кодовых слов, слов данных).
    private static readonly (int Count, int Total, int Data)[][] BlocksM =
    {
        new[] { (1, 26, 16) },
        new[] { (1, 44, 28) },
        new[] { (1, 70, 44) },
        new[] { (2, 50, 32) },
        new[] { (2, 67, 43) },
        new[] { (4, 43, 27) },
        new[] { (4, 49, 31) },
        new[] { (2, 60, 38), (2, 61, 39) },
        new[] { (3, 58, 36), (2, 59, 37) },
        new[] { (4, 69, 43), (1, 70, 44) },
        new[] { (1, 80, 50), (4, 81, 51) },
        new[] { (6, 58, 36), (2, 59, 37) },
        new[] { (8, 59, 37), (1, 60, 38) },
        new[] { (4, 64, 40), (5, 65, 41) },
        new[] { (5, 65, 41), (5, 66, 42) },
        new[] { (7, 73, 45), (3, 74, 46) },
        new[] { (10, 74, 46), (1, 75, 47) },
        new[] { (9, 69, 43), (4, 70, 44) },
        new[] { (3, 70, 44), (11, 71, 45) },
        new[] { (3, 67, 41), (13, 68, 42) },
    };

    // Координаты центров корректирующих шаблонов (версии 1–20).
    private static readonly int[][] AlignPositions =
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
        new[] { 6, 30, 54 },
        new[] { 6, 32, 58 },
        new[] { 6, 34, 62 },
        new[] { 6, 26, 46, 66 },
        new[] { 6, 26, 48, 70 },
        new[] { 6, 26, 50, 74 },
        new[] { 6, 30, 54, 78 },
        new[] { 6, 30, 56, 82 },
        new[] { 6, 30, 58, 86 },
        new[] { 6, 34, 62, 90 },
    };

    private static readonly byte[] GfExp = new byte[512];
    private static readonly byte[] GfLog = new byte[256];

    static QrCode()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)x;
            GfLog[x] = (byte)i;
            x <<= 1;
            if ((x & 0x100) != 0) x ^= 0x11D;
        }
        for (var i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
    }

    public const int MaxTextBytes = 666;

    /// <summary>Строит матрицу QR-кода для текста. Бросает ArgumentException, если текст слишком длинный.</summary>
    public static QrMatrix EncodeMatrix(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? "");
        var version = 0;
        for (var v = 1; v <= 20; v++)
        {
            var dataCodewords = DataCodewords(v);
            var countBits = v <= 9 ? 8 : 16;
            if (bytes.Length > (v <= 9 ? 255 : 65535)) continue;
            var bits = 4L + countBits + bytes.Length * 8L;
            if (bits <= dataCodewords * 8L) { version = v; break; }
        }
        if (version == 0) throw new ArgumentException("Текст слишком длинный для QR-кода");

        var codewords = BuildCodewords(bytes, version);
        var size = 17 + 4 * version;
        bool[,]? best = null;
        var bestMask = 0;
        var bestLost = double.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var m = MakeMatrix(version, size, test: true, mask, codewords);
            var lost = LostPoint(m, size);
            if (mask == 0 || lost < bestLost)
            {
                bestLost = lost;
                bestMask = mask;
                best = m;
            }
        }
        // Перерисовываем выбранную маску с настоящей служебной информацией (формат/версия).
        var final = MakeMatrix(version, size, test: false, bestMask, codewords);
        return new QrMatrix { Version = version, Mask = bestMask, Modules = final };
    }

    /// <summary>Растровое изображение QR-кода: чёрные модули на белом фоне с белым полем.</summary>
    public static BitmapSource RenderBitmap(string text, int scale, int quietZone = 4)
    {
        var qr = EncodeMatrix(text);
        var size = qr.Size;
        scale = Math.Clamp(scale, 1, 32);
        quietZone = Math.Clamp(quietZone, 0, 16);
        var total = (size + quietZone * 2) * scale;
        var pixels = new int[total * total];
        const int white = unchecked((int)0xFFFFFFFF);
        const int black = unchecked((int)0xFF000000);
        for (var i = 0; i < pixels.Length; i++) pixels[i] = white;
        for (var r = 0; r < size; r++)
        {
            for (var c = 0; c < size; c++)
            {
                if (!qr.Modules[r, c]) continue;
                var y0 = (r + quietZone) * scale;
                var x0 = (c + quietZone) * scale;
                for (var dy = 0; dy < scale; dy++)
                {
                    var row = (y0 + dy) * total + x0;
                    for (var dx = 0; dx < scale; dx++) pixels[row + dx] = black;
                }
            }
        }
        var bmp = new WriteableBitmap(total, total, 96, 96, PixelFormats.Bgr32, null);
        bmp.WritePixels(new Int32Rect(0, 0, total, total), pixels, total * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    private static int DataCodewords(int version)
    {
        var total = 0;
        foreach (var g in BlocksM[version - 1]) total += g.Count * g.Data;
        return total;
    }

    private static List<byte> BuildCodewords(byte[] data, int version)
    {
        var totalData = DataCodewords(version);
        var bits = new List<bool>(totalData * 8 + 16);
        void Put(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }
        Put(4, 4); // байтовый режим
        Put(data.Length, version <= 9 ? 8 : 16);
        foreach (var b in data) Put(b, 8);
        if (bits.Count + 4 <= totalData * 8) Put(0, 4);
        while (bits.Count % 8 != 0) bits.Add(false);
        var dataBytes = new List<byte>(totalData);
        for (var i = 0; i < bits.Count; i += 8)
        {
            var v = 0;
            for (var j = 0; j < 8; j++) v = (v << 1) | (bits[i + j] ? 1 : 0);
            dataBytes.Add((byte)v);
        }
        var pad = 0;
        while (dataBytes.Count < totalData)
        {
            dataBytes.Add(pad % 2 == 0 ? (byte)0xEC : (byte)0x11);
            pad++;
        }

        var blocks = new List<(int Data, int Ec)>();
        foreach (var g in BlocksM[version - 1])
            for (var i = 0; i < g.Count; i++)
                blocks.Add((g.Data, g.Total - g.Data));

        var dataBlocks = new List<byte[]>();
        var ecBlocks = new List<byte[]>();
        var offset = 0;
        foreach (var (dc, ec) in blocks)
        {
            var block = new byte[dc];
            Array.Copy(dataBytes.ToArray(), offset, block, 0, dc);
            offset += dc;
            dataBlocks.Add(block);
            ecBlocks.Add(ComputeEcc(block, ec));
        }

        var maxDc = blocks.Max(b => b.Data);
        var maxEc = blocks.Max(b => b.Ec);
        var result = new List<byte>(dataBlocks.Sum(b => b.Length) + ecBlocks.Sum(b => b.Length));
        for (var i = 0; i < maxDc; i++)
            foreach (var b in dataBlocks)
                if (i < b.Length) result.Add(b[i]);
        for (var i = 0; i < maxEc; i++)
            foreach (var b in ecBlocks)
                if (i < b.Length) result.Add(b[i]);
        return result;
    }

    private static byte GfMul(byte a, byte b) => a == 0 || b == 0 ? (byte)0 : GfExp[GfLog[a] + GfLog[b]];

    private static byte[] RsGenerator(int degree)
    {
        var poly = new byte[] { 1 };
        for (var i = 0; i < degree; i++)
        {
            var next = new byte[poly.Length + 1];
            var alpha = GfExp[i % 255];
            for (var j = 0; j < poly.Length; j++)
            {
                next[j] ^= poly[j];
                next[j + 1] ^= GfMul(poly[j], alpha);
            }
            poly = next;
        }
        return poly;
    }

    private static byte[] ComputeEcc(byte[] data, int ecCount)
    {
        var gen = RsGenerator(ecCount);
        var rem = new byte[ecCount];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            for (var i = 0; i < ecCount - 1; i++) rem[i] = rem[i + 1];
            rem[ecCount - 1] = 0;
            if (factor == 0) continue;
            for (var i = 0; i < ecCount; i++)
                rem[i] ^= GfMul(factor, gen[i + 1]);
        }
        return rem;
    }

    private static int BchDigit(int data)
    {
        var digit = 0;
        while (data != 0) { digit++; data >>= 1; }
        return digit;
    }

    private static int BchTypeInfo(int data)
    {
        const int g15 = 0x537;
        var d = data << 10;
        while (BchDigit(d) - BchDigit(g15) >= 0) d ^= g15 << (BchDigit(d) - BchDigit(g15));
        return ((data << 10) | d) ^ 0x5412;
    }

    private static int BchTypeNumber(int data)
    {
        const int g18 = 0x1F25;
        var d = data << 12;
        while (BchDigit(d) - BchDigit(g18) >= 0) d ^= g18 << (BchDigit(d) - BchDigit(g18));
        return (data << 12) | d;
    }

    private static bool MaskBit(int mask, int i, int j) => mask switch
    {
        0 => (i + j) % 2 == 0,
        1 => i % 2 == 0,
        2 => j % 3 == 0,
        3 => (i + j) % 3 == 0,
        4 => (i / 2 + j / 3) % 2 == 0,
        5 => (i * j) % 2 + (i * j) % 3 == 0,
        6 => ((i * j) % 2 + (i * j) % 3) % 2 == 0,
        _ => ((i * j) % 3 + (i + j) % 2) % 2 == 0,
    };

    private static bool[,] MakeMatrix(int version, int size, bool test, int mask, List<byte> data)
    {
        var m = new bool?[size, size];

        SetupFinder(m, size, 0, 0);
        SetupFinder(m, size, size - 7, 0);
        SetupFinder(m, size, 0, size - 7);

        var pos = AlignPositions[version - 1];
        for (var i = 0; i < pos.Length; i++)
        {
            for (var j = 0; j < pos.Length; j++)
            {
                var row = pos[i];
                var col = pos[j];
                if (m[row, col] != null) continue;
                for (var r = -2; r <= 2; r++)
                {
                    for (var c = -2; c <= 2; c++)
                    {
                        var dark = r == -2 || r == 2 || c == -2 || c == 2 || (r == 0 && c == 0);
                        m[row + r, col + c] = dark;
                    }
                }
            }
        }

        for (var r = 8; r < size - 8; r++)
            if (m[r, 6] == null) m[r, 6] = r % 2 == 0;
        for (var c = 8; c < size - 8; c++)
            if (m[6, c] == null) m[6, c] = c % 2 == 0;

        // Формат: уровень M = 00, маска в младших 3 битах.
        var formatBits = BchTypeInfo(mask);
        for (var i = 0; i < 15; i++)
        {
            var mod = !test && ((formatBits >> i) & 1) == 1;
            if (i < 6) m[i, 8] = mod;
            else if (i < 8) m[i + 1, 8] = mod;
            else m[size - 15 + i, 8] = mod;
        }
        for (var i = 0; i < 15; i++)
        {
            var mod = !test && ((formatBits >> i) & 1) == 1;
            if (i < 8) m[8, size - i - 1] = mod;
            else if (i < 9) m[8, 15 - i - 1 + 1] = mod;
            else m[8, 15 - i - 1] = mod;
        }
        m[size - 8, 8] = !test;

        if (version >= 7)
        {
            var versionBits = BchTypeNumber(version);
            for (var i = 0; i < 18; i++)
            {
                var mod = !test && ((versionBits >> i) & 1) == 1;
                m[i / 3, i % 3 + size - 8 - 3] = mod;
            }
            for (var i = 0; i < 18; i++)
            {
                var mod = !test && ((versionBits >> i) & 1) == 1;
                m[i % 3 + size - 8 - 3, i / 3] = mod;
            }
        }

        // Раскладка данных «змейкой» из правого нижнего угла, по две колонки, минуя колонку 6.
        var inc = -1;
        var rowIdx = size - 1;
        var bitIndex = 7;
        var byteIndex = 0;
        for (var col = size - 1; col > 0; col -= 2)
        {
            if (col == 6) col--;
            while (true)
            {
                for (var c = 0; c < 2; c++)
                {
                    var cc = col - c;
                    if (m[rowIdx, cc] == null)
                    {
                        var dark = false;
                        if (byteIndex < data.Count)
                            dark = ((data[byteIndex] >> bitIndex) & 1) == 1;
                        if (MaskBit(mask, rowIdx, cc)) dark = !dark;
                        m[rowIdx, cc] = dark;
                        bitIndex--;
                        if (bitIndex == -1) { byteIndex++; bitIndex = 7; }
                    }
                }
                rowIdx += inc;
                if (rowIdx < 0 || rowIdx >= size)
                {
                    rowIdx -= inc;
                    inc = -inc;
                    break;
                }
            }
        }

        var result = new bool[size, size];
        for (var r = 0; r < size; r++)
            for (var c = 0; c < size; c++)
                result[r, c] = m[r, c] ?? false;
        return result;
    }

    private static void SetupFinder(bool?[,] m, int size, int row, int col)
    {
        for (var r = -1; r <= 7; r++)
        {
            if (row + r <= -1 || row + r >= size) continue;
            for (var c = -1; c <= 7; c++)
            {
                if (col + c <= -1 || col + c >= size) continue;
                var dark = (r >= 0 && r <= 6 && (c == 0 || c == 6)) ||
                           (c >= 0 && c <= 6 && (r == 0 || r == 6)) ||
                           (r >= 2 && r <= 4 && c >= 2 && c <= 4);
                m[row + r, col + c] = dark;
            }
        }
    }

    private static double LostPoint(bool[,] m, int size)
    {
        double lost = 0;
        // Правило 1: соседние модули одного цвета (окно 3×3).
        for (var row = 0; row < size; row++)
        {
            for (var col = 0; col < size; col++)
            {
                var same = 0;
                var dark = m[row, col];
                for (var r = -1; r <= 1; r++)
                {
                    if (row + r < 0 || row + r >= size) continue;
                    for (var c = -1; c <= 1; c++)
                    {
                        if (col + c < 0 || col + c >= size) continue;
                        if (r == 0 && c == 0) continue;
                        if (dark == m[row + r, col + c]) same++;
                    }
                }
                if (same > 5) lost += 3 + same - 5;
            }
        }
        // Правило 2: блоки 2×2.
        for (var row = 0; row < size - 1; row++)
        {
            for (var col = 0; col < size - 1; col++)
            {
                var count = 0;
                if (m[row, col]) count++;
                if (m[row + 1, col]) count++;
                if (m[row, col + 1]) count++;
                if (m[row + 1, col + 1]) count++;
                if (count == 0 || count == 4) lost += 3;
            }
        }
        // Правило 3: шаблон 1:1:3:1:1 с светлыми полями (горизонтально и вертикально).
        for (var row = 0; row < size; row++)
        {
            for (var col = 0; col < size - 6; col++)
            {
                if (m[row, col] && !m[row, col + 1] && m[row, col + 2] && m[row, col + 3] &&
                    m[row, col + 4] && !m[row, col + 5] && m[row, col + 6]) lost += 40;
            }
        }
        for (var col = 0; col < size; col++)
        {
            for (var row = 0; row < size - 6; row++)
            {
                if (m[row, col] && !m[row + 1, col] && m[row + 2, col] && m[row + 3, col] &&
                    m[row + 4, col] && !m[row + 5, col] && m[row + 6, col]) lost += 40;
            }
        }
        // Правило 4: баланс тёмных и светлых модулей.
        var darkCount = 0;
        for (var col = 0; col < size; col++)
            for (var row = 0; row < size; row++)
                if (m[row, col]) darkCount++;
        var ratio = Math.Abs(100.0 * darkCount / size / size - 50) / 5.0;
        lost += ratio * 10;
        return lost;
    }
}
