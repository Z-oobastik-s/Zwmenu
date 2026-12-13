using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using SkiaSharp;

namespace Zwmenu.Thumbs;

/// <summary>
/// Эскизы WebP и SVG для проводника. Крутится в dllhost, не внутри Explorer.
/// </summary>
[SupportedOSPlatform("windows")]
[ComVisible(true)]
[Guid(ShellThumb.Clsid)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class ShellThumb : IThumbnailProvider, IInitializeWithStream, IInitializeWithFile
{
    public const string Clsid = "6f4c2a91-8e3d-4b7a-9c15-2d6e8f0a4b33";
    public const string HandlerKey = "{e357fccd-a995-4576-b8a0-c6c0f5d8e1c0}";

    byte[]? _bytes;
    string _ext = "";
    string? _path;

    public void Initialize(IStream stream, uint mode)
    {
        _path = null;
        _ext = "";
        _bytes = ReadStream(stream);
    }

    public void Initialize(string filePath, uint mode)
    {
        _bytes = null;
        _path = filePath;
        _ext = Path.GetExtension(filePath);
    }

    public void GetThumbnail(uint cx, out IntPtr phbmp, out WtsAlpha alpha)
    {
        phbmp = IntPtr.Zero;
        alpha = WtsAlpha.Unknown;
        int edge = (int)Math.Clamp(cx, 16u, 1024u);
        using SKBitmap? bitmap = Build(edge);
        if (bitmap == null)
            throw new COMException("Эскиз не собрался", unchecked((int)0x80004005));
        phbmp = ToHBitmap(bitmap);
        alpha = WtsAlpha.Argb;
    }

    SKBitmap? Build(int edge)
    {
        if (!string.IsNullOrWhiteSpace(_path))
            return PhotoCodec.Thumbnail(_path, edge);
        if (_bytes == null || _bytes.Length == 0)
            return null;
        return PhotoCodec.Thumbnail(_bytes, edge, _ext);
    }

    static byte[] ReadStream(IStream stream)
    {
        const long cap = PhotoCodec.MaxBytes;
        using var ms = new MemoryStream();
        var buf = new byte[64 * 1024];
        IntPtr readPtr = Marshal.AllocHGlobal(4);
        try
        {
            while (ms.Length < cap)
            {
                Marshal.WriteInt32(readPtr, 0);
                stream.Read(buf, buf.Length, readPtr);
                int read = Marshal.ReadInt32(readPtr);
                if (read <= 0)
                    break;
                ms.Write(buf, 0, read);
                if (read < buf.Length)
                    break;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(readPtr);
        }

        return ms.ToArray();
    }

    static IntPtr ToHBitmap(SKBitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        var info = new BITMAPINFO
        {
            biSize = 40,
            biWidth = w,
            biHeight = -h,
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0
        };
        IntPtr bits = IntPtr.Zero;
        IntPtr hbmp = CreateDIBSection(IntPtr.Zero, ref info, 0, out bits, IntPtr.Zero, 0);
        if (hbmp == IntPtr.Zero || bits == IntPtr.Zero)
            throw new COMException("HBITMAP", unchecked((int)0x80004005));

        int srcStride = bitmap.RowBytes;
        int dstStride = w * 4;
        IntPtr src = bitmap.GetPixels();
        for (int y = 0; y < h; y++)
            CopyMemory(bits + y * dstStride, src + y * srcStride, (UIntPtr)dstStride);
        return hbmp;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFO
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public int biCompression;
        public int biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public int biClrUsed;
        public int biClrImportant;
    }

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);
}

public enum WtsAlpha
{
    Unknown = 0,
    Rgb = 1,
    Argb = 2
}

[ComImport]
[Guid("e357fccd-a995-4576-b8a0-c6c0f5d8e1c0")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IThumbnailProvider
{
    void GetThumbnail(uint cx, out IntPtr phbmp, out WtsAlpha alpha);
}

[ComImport]
[Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInitializeWithStream
{
    void Initialize(IStream stream, uint grfMode);
}

[ComImport]
[Guid("b7d14566-1740-44ba-a1ab-ae5e7c6f4acd")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IInitializeWithFile
{
    void Initialize([MarshalAs(UnmanagedType.LPWStr)] string pszFilePath, uint grfMode);
}
