using System.IO;
using System.Windows.Input;
using Cursor = System.Windows.Input.Cursor;
using Mouse = System.Windows.Input.Mouse;

namespace Zwmenu.Overlay;

/// <summary>Светлый текстовый курсор: системный I beam на тёмном фоне почти не виден.</summary>
static class EditorCursors
{
    static Cursor? _ibeam;

    public static Cursor IBeam => _ibeam ??= LoadIBeam();

    static Cursor LoadIBeam()
    {
        try
        {
            using var stream = BuildCur();
            return new Cursor(stream);
        }
        catch
        {
            return Cursors.IBeam;
        }
    }

    static MemoryStream BuildCur()
    {
        const int size = 32;
        var xor = new byte[size * size * 4];
        var and = new byte[size * size / 8];
        for (int i = 0; i < and.Length; i++)
            and[i] = 0xFF;

        void Plot(int x, int y, byte r, byte g, byte b)
        {
            if ((uint)x >= size || (uint)y >= size)
                return;
            int px = (y * size + x) * 4;
            xor[px] = b;
            xor[px + 1] = g;
            xor[px + 2] = r;
            xor[px + 3] = 255;
            int bit = y * size + x;
            and[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        }

        void Stem(int x, int y0, int y1)
        {
            for (int y = y0; y <= y1; y++)
            {
                Plot(x - 1, y, 0x08, 0x09, 0x0B);
                Plot(x, y, 0xF4, 0xF7, 0xFA);
                Plot(x + 1, y, 0x08, 0x09, 0x0B);
            }
        }

        void Bar(int x0, int x1, int y)
        {
            for (int x = x0; x <= x1; x++)
            {
                Plot(x, y - 1, 0x08, 0x09, 0x0B);
                Plot(x, y, 0xF4, 0xF7, 0xFA);
                Plot(x, y + 1, 0x08, 0x09, 0x0B);
            }
        }

        Stem(16, 4, 27);
        Bar(11, 21, 4);
        Bar(11, 21, 27);

        var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write((ushort)0);
        w.Write((ushort)2);
        w.Write((ushort)1);
        w.Write((byte)size);
        w.Write((byte)size);
        w.Write((byte)0);
        w.Write((byte)0);
        w.Write((ushort)16);
        w.Write((ushort)16);
        int imageSize = 40 + xor.Length + and.Length;
        w.Write(imageSize);
        w.Write(22);
        w.Write(40);
        w.Write(size);
        w.Write(size * 2);
        w.Write((ushort)1);
        w.Write((ushort)32);
        w.Write(0);
        w.Write(xor.Length);
        w.Write(0);
        w.Write(0);
        w.Write(0);
        w.Write(0);
        for (int y = size - 1; y >= 0; y--)
            w.Write(xor, y * size * 4, size * 4);
        for (int y = size - 1; y >= 0; y--)
        {
            int rowBits = size;
            int stride = ((rowBits + 31) / 32) * 4;
            var row = new byte[stride];
            for (int x = 0; x < size; x++)
            {
                int bit = y * size + x;
                if ((and[bit / 8] & (0x80 >> (bit % 8))) != 0)
                    row[x / 8] |= (byte)(0x80 >> (x % 8));
            }
            w.Write(row);
        }
        ms.Position = 0;
        return ms;
    }

    public static void KeepMouse(Cursor cursor) => Mouse.SetCursor(cursor);
}
