using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace HuayuanPreview.R2;

// Fixed QR version 4-L, byte encoding, mask 0 (ISO/IEC 18004).
internal sealed class NeteaseQr : Control
{
    private const int Size = 33;
    private readonly bool[,] modules = new bool[Size, Size];
    private readonly bool[,] reserved = new bool[Size, Size];

    internal NeteaseQr(string url)
    {
        Width = Height = 205;
        var bytes = System.Text.Encoding.ASCII.GetBytes(url);
        if (bytes.Length > 78) throw new ArgumentException("登录链接过长");
        var bits = new List<bool>();
        void Append(int value, int width)
        {
            for (var i = width - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }
        Append(4, 4);
        Append(bytes.Length, 8);
        foreach (var value in bytes) Append(value, 8);
        Append(0, Math.Min(4, 640 - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (var pad = 0; bits.Count < 640; pad++) Append(pad % 2 == 0 ? 0xec : 0x11, 8);
        var codewords = new byte[80];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) codewords[i / 8] |= (byte)(1 << (7 - i % 8));
        foreach (var word in ErrorCorrection(codewords)) Append(word, 8);

        MarkFinder(3, 3);
        MarkFinder(Size - 4, 3);
        MarkFinder(3, Size - 4);
        for (var i = 8; i < Size - 8; i++)
        {
            Mark(i, 6, i % 2 == 0);
            Mark(6, i, i % 2 == 0);
        }
        for (var y = -2; y <= 2; y++)
        for (var x = -2; x <= 2; x++)
            Mark(26 + x, 26 + y, Math.Max(Math.Abs(x), Math.Abs(y)) != 1);

        // Error-correction level L and mask 0, including the standard format xor mask.
        const int format = 0x77c4;
        bool FormatBit(int index) => ((format >> index) & 1) != 0;
        for (var i = 0; i < 6; i++) Mark(8, i, FormatBit(i));
        Mark(8, 7, FormatBit(6));
        Mark(8, 8, FormatBit(7));
        Mark(7, 8, FormatBit(8));
        for (var i = 9; i < 15; i++) Mark(14 - i, 8, FormatBit(i));
        for (var i = 0; i < 8; i++) Mark(Size - 1 - i, 8, FormatBit(i));
        for (var i = 8; i < 15; i++) Mark(8, Size - 15 + i, FormatBit(i));
        Mark(8, Size - 8, true);

        var next = 0;
        var up = true;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right--;
            for (var row = 0; row < Size; row++)
            for (var delta = 0; delta < 2; delta++)
            {
                var x = right - delta;
                var y = up ? Size - 1 - row : row;
                if (reserved[x, y]) continue;
                modules[x, y] = (next < bits.Count && bits[next]) ^ ((x + y) % 2 == 0);
                next++;
            }
            up = !up;
        }
    }

    private void Mark(int x, int y, bool dark)
    {
        if (x < 0 || y < 0 || x >= Size || y >= Size) return;
        modules[x, y] = dark;
        reserved[x, y] = true;
    }

    private void MarkFinder(int cx, int cy)
    {
        for (var y = -4; y <= 4; y++)
        for (var x = -4; x <= 4; x++)
            Mark(cx + x, cy + y, Math.Max(Math.Abs(x), Math.Abs(y)) is not (2 or 4));
    }

    private static byte[] ErrorCorrection(byte[] words)
    {
        const int degree = 20;
        var generator = new byte[degree];
        generator[^1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                generator[j] = Multiply(generator[j], root);
                if (j + 1 < degree) generator[j] ^= generator[j + 1];
            }
            root = Multiply(root, 2);
        }
        var result = new byte[degree];
        foreach (var word in words)
        {
            var factor = (byte)(word ^ result[0]);
            for (var i = 0; i < degree; i++)
                result[i] = (byte)((i + 1 == degree ? 0 : result[i + 1]) ^ Multiply(generator[i], factor));
        }
        return result;
    }

    private static byte Multiply(byte a, byte b)
    {
        var product = 0;
        for (var i = 7; i >= 0; i--)
        {
            product = (product << 1) ^ ((product >> 7) * 0x11d);
            product ^= ((b >> i) & 1) * a;
        }
        return (byte)product;
    }

    public override void Render(DrawingContext context)
    {
        const int scale = 5;
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
            if (modules[x, y]) context.FillRectangle(Brushes.Black, new Rect((x + 4) * scale, (y + 4) * scale, scale, scale));
    }
}
