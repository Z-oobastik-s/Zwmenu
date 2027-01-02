using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zwmenu.Thumbs;
using DrawingImage = System.Drawing.Image;

namespace Zwmenu.Services;

/// <summary>Лёгкие круглые эскизы полки. Диск и кодек только в фоне, кэш ограничен.</summary>
static class ShelfThumb
{
    static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, string?> Heads = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentQueue<string> Order = new();
    static readonly ConcurrentQueue<string> HeadOrder = new();
    static readonly SemaphoreSlim Gate = new(2);
    static readonly BlockingCollection<StaJob> StaJobs = new();
    const int Cap = 80;
    const int HeadCap = 32;

    static readonly object StaGate = new();
    static Thread? Sta;

    static void EnsureSta()
    {
        if (Sta != null)
            return;
        lock (StaGate)
        {
            if (Sta != null)
                return;
            var sta = new Thread(StaLoop)
            {
                IsBackground = true,
                Name = "ZwmenuShelfThumb"
            };
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            Sta = sta;
        }
    }

    readonly record struct StaJob(Func<ImageSource?> Work, TaskCompletionSource<ImageSource?> Done);

    static void StaLoop()
    {
        foreach (var job in StaJobs.GetConsumingEnumerable())
        {
            try { job.Done.TrySetResult(job.Work()); }
            catch { job.Done.TrySetResult(null); }
        }
    }

    static ImageSource? OnSta(Func<ImageSource?> work)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return work();
        EnsureSta();
        var done = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        StaJobs.Add(new StaJob(work, done));
        return done.Task.GetAwaiter().GetResult();
    }

    public static bool TryGetCached(string path, bool photo, int edge, out ImageSource? icon)
    {
        icon = null;
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return Cache.TryGetValue(Key(path, photo, edge), out icon);
    }

    public static ImageSource? Get(string path, bool photo, int edge = 64)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string key = Key(path, photo, edge);
        if (Cache.TryGetValue(key, out var hit))
            return hit;
        Gate.Wait();
        try
        {
            if (Cache.TryGetValue(key, out hit))
                return hit;
            ImageSource? made = Decode(path, photo, edge);
            Remember(key, made);
            return made;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static string? ReadHead(string path, int lines = 7, int bytes = 900)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        if (Heads.TryGetValue(path, out var cached))
            return cached;
        string? text = ReadHeadCore(path, lines, bytes);
        Heads[path] = text;
        HeadOrder.Enqueue(path);
        while (Heads.Count > HeadCap && HeadOrder.TryDequeue(out var old))
            Heads.TryRemove(old, out _);
        return text;
    }

    static string? ReadHeadCore(string path, int lines, int bytes)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0)
                return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int take = (int)Math.Min(bytes, stream.Length);
            byte[] buf = new byte[take];
            int got = stream.Read(buf, 0, take);
            if (got <= 0)
                return "";
            for (int i = 0; i < got; i++)
            {
                if (buf[i] == 0)
                    return null;
            }

            string text = System.Text.Encoding.UTF8.GetString(buf, 0, got).Replace("\r\n", "\n");
            var parts = text.Split('\n');
            if (parts.Length > lines)
                text = string.Join('\n', parts.Take(lines));
            return text.TrimEnd();
        }
        catch
        {
            return null;
        }
    }

    static string Key(string path, bool photo, int edge) => path + "|" + edge + "|" + (photo ? "p" : "i");

    static void Remember(string key, ImageSource? made)
    {
        if (!Cache.TryAdd(key, made))
            return;
        Order.Enqueue(key);
        while (Cache.Count > Cap && Order.TryDequeue(out var old))
            Cache.TryRemove(old, out _);
    }

    static ImageSource? Decode(string path, bool photo, int edge)
    {
        try
        {
            if (photo)
            {
                using var sk = PhotoCodec.Thumbnail(path, Math.Max(edge, 48));
                if (sk != null)
                {
                    using var cover = CoverSquare(sk, edge);
                    var live = FromSkia(cover ?? sk);
                    if (live != null)
                        return live;
                }
            }

            return OnSta(() =>
            {
                var gdi = photo ? GdiPhoto(path, edge) : null;
                return gdi ?? IconImage(path, edge);
            });
        }
        catch
        {
            return null;
        }
    }

    static ImageSource? GdiPhoto(string path, int edge)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var img = DrawingImage.FromStream(stream, false, false);
            using var bmp = new Bitmap(img);
            return FromGdi(bmp, edge, cover: KeepCover(bmp.Width, bmp.Height));
        }
        catch
        {
            return null;
        }
    }

    static ImageSource? FromSkia(SkiaSharp.SKBitmap sk)
    {
        try
        {
            SkiaSharp.SKBitmap src = sk;
            SkiaSharp.SKBitmap? copy = null;
            if (sk.ColorType != SkiaSharp.SKColorType.Bgra8888)
            {
                copy = sk.Copy(SkiaSharp.SKColorType.Bgra8888);
                if (copy == null)
                    return null;
                src = copy;
            }

            try
            {
                var wb = new WriteableBitmap(src.Width, src.Height, 96, 96, PixelFormats.Bgra32, null);
                wb.WritePixels(new Int32Rect(0, 0, src.Width, src.Height), src.GetPixels(), src.ByteCount, src.RowBytes);
                wb.Freeze();
                return wb;
            }
            finally
            {
                copy?.Dispose();
            }
        }
        catch
        {
            return null;
        }
    }

    static ImageSource? IconImage(string path, int edge)
    {
        IntPtr icon = IntPtr.Zero;
        try
        {
            var info = new ShFileInfo();
            uint flags = 0x100 | 0x1;
            if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), flags) == IntPtr.Zero || info.hIcon == IntPtr.Zero)
                return null;
            icon = info.hIcon;
            using var source = Icon.FromHandle(icon);
            using var bmp = source.ToBitmap();
            return FromGdi(bmp, edge, cover: false);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (icon != IntPtr.Zero)
                DestroyIcon(icon);
        }
    }

    static bool KeepCover(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return true;
        float aspect = width / (float)height;
        return aspect <= 1.85f && aspect >= 0.54f;
    }

    static SkiaSharp.SKBitmap? CoverSquare(SkiaSharp.SKBitmap src, int edge)
    {
        if (src.Width <= 0 || src.Height <= 0 || edge < 8)
            return null;
        if (src.Width == edge && src.Height == edge)
            return src.Copy();
        bool cover = KeepCover(src.Width, src.Height);
        float scale = cover
            ? Math.Max(edge / (float)src.Width, edge / (float)src.Height)
            : Math.Min(edge / (float)src.Width, edge / (float)src.Height);
        int dw = Math.Max(1, (int)Math.Round(src.Width * scale));
        int dh = Math.Max(1, (int)Math.Round(src.Height * scale));
        using var scaled = src.Resize(new SkiaSharp.SKImageInfo(dw, dh), SkiaSharp.SKFilterQuality.Low);
        if (scaled == null)
            return null;
        var dst = new SkiaSharp.SKBitmap(edge, edge, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        dst.Erase(SkiaSharp.SKColors.Transparent);
        using var canvas = new SkiaSharp.SKCanvas(dst);
        canvas.DrawBitmap(scaled, (edge - dw) / 2, (edge - dh) / 2);
        return dst;
    }

    static ImageSource? FromGdi(Bitmap bmp, int edge, bool cover)
    {
        using var sized = new Bitmap(edge, edge, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(sized))
        {
            g.Clear(System.Drawing.Color.Transparent);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
            if (bmp.Width > 0 && bmp.Height > 0)
            {
                float scale = cover
                    ? Math.Max(edge / (float)bmp.Width, edge / (float)bmp.Height)
                    : Math.Min(edge / (float)bmp.Width, edge / (float)bmp.Height);
                int dw = Math.Max(1, (int)Math.Round(bmp.Width * scale));
                int dh = Math.Max(1, (int)Math.Round(bmp.Height * scale));
                g.DrawImage(bmp, (edge - dw) / 2, (edge - dh) / 2, dw, dh);
            }
            else
                g.DrawImage(bmp, 0, 0, edge, edge);
        }

        var data = sized.LockBits(new Rectangle(0, 0, edge, edge), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var wb = new WriteableBitmap(edge, edge, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, edge, edge), data.Scan0, data.Stride * edge, data.Stride);
            wb.Freeze();
            return wb;
        }
        finally
        {
            sized.UnlockBits(data);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr hIcon);
}
