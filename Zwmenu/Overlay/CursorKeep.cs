using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zwmenu.Overlay;

/// <summary>
/// На части видеокарт стрелка пропадает над окном WPF, хотя клики доходят.
/// Пока окно открыто, возвращаем видимый курсор и заново рисуем окно, если кадр оборвался.
/// </summary>
static class CursorKeep
{
    const int WmSetCursor = 0x0020;
    const int IdcArrow = 32512;
    const uint RdwInvalidate = 0x0001;
    const uint RdwAllChildren = 0x0080;
    const uint RdwUpdateNow = 0x0100;
    const uint RdwFrame = 0x0400;
    const int CursorShowing = 0x0001;

    static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    static readonly HashSet<Window> Open = new();
    static readonly HashSet<Window> Watched = new();
    static IntPtr _arrow;
    static bool _installed;
    static int _paintQueued;

    public static void Install()
    {
        if (_installed)
            return;
        _installed = true;
        Timer.Tick += (_, _) => Paint();
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
    }

    static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Window window
            || sender is ScreenshotOverlayWindow
            || sender is DeskPetWindow
            || sender is ShelfWindow
            || sender is ShelfDockWindow
            || sender is ShelfFanWindow
            || sender is ShelfPeekWindow
            || sender is ShelfBinWindow)
            return;
        if (!Watched.Add(window))
            return;
        if (window.Cursor == null)
            window.Cursor = Cursors.Arrow;
        window.SnapsToDevicePixels = true;
        window.UseLayoutRounding = true;
        window.QueryCursor += OnQueryCursor;
        window.IsVisibleChanged += (_, _) => Sync(window);
        window.ContentRendered += (_, _) => Repaint(window);
        window.Activated += (_, _) => Repaint(window);
        window.StateChanged += (_, _) => window.Dispatcher.BeginInvoke(() => Repaint(window), DispatcherPriority.Loaded);
        window.SizeChanged += (_, _) => Repaint(window);
        window.Closed += (_, _) =>
        {
            Watched.Remove(window);
            Open.Remove(window);
            SyncTimer();
        };
        Hook(window);
        Sync(window);
        Repaint(window);
    }

    static void OnQueryCursor(object sender, QueryCursorEventArgs e)
    {
        if (e.Cursor != null || sender is not Window window)
            return;
        if (window.Cursor == Cursors.None)
            return;
        e.Cursor = window.Cursor ?? Cursors.Arrow;
        e.Handled = true;
    }

    static void Hook(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            window.SourceInitialized += (_, _) => Hook(window);
            return;
        }
        HwndSource.FromHwnd(hwnd)?.AddHook(OnMessage);
    }

    static IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmSetCursor)
        {
            var source = HwndSource.FromHwnd(hwnd);
            // Одно сообщение на пачку движений: иначе наведение по колесу забивает очередь.
            if (source != null && Interlocked.Exchange(ref _paintQueued, 1) == 0)
            {
                source.Dispatcher.BeginInvoke(() =>
                {
                    Interlocked.Exchange(ref _paintQueued, 0);
                    Paint();
                }, DispatcherPriority.Input);
            }
        }
        return IntPtr.Zero;
    }

    public static void Note(Window window)
    {
        if (Watched.Contains(window))
            Sync(window);
    }

    static void Sync(Window window)
    {
        // Спрятанное колесо остаётся Visible за краем экрана: курсорный таймер тогда не крутим.
        if (window.IsVisible && window.Opacity > 0.05)
        {
            if (Open.Add(window))
                EnsureShown();
        }
        else
        {
            Open.Remove(window);
        }

        SyncTimer();
    }

    static void SyncTimer()
    {
        if (Open.Count > 0)
        {
            if (!Timer.IsEnabled)
                Timer.Start();
            Paint();
        }
        else if (Timer.IsEnabled)
        {
            Timer.Stop();
        }
    }

    static int _suspended;

    public static void Suspend() => Interlocked.Increment(ref _suspended);

    public static void Resume()
    {
        int now;
        do
        {
            now = Volatile.Read(ref _suspended);
            if (now <= 0)
                return;
        }
        while (Interlocked.CompareExchange(ref _suspended, now - 1, now) != now);
        Paint();
    }

    static void Paint()
    {
        if (Volatile.Read(ref _suspended) > 0 || EdgeCarryCue.Parked)
            return;
        if (PointerHiddenByWindow())
            return;

        EdgeCarryCue.EnsureNormal();
        if (!CursorIsShowing())
            EnsureShown();

        IntPtr cursor = GetCursor();
        if (cursor == IntPtr.Zero)
        {
            if (_arrow == IntPtr.Zero)
                _arrow = LoadCursor(IntPtr.Zero, IdcArrow);
            cursor = _arrow;
            if (cursor != IntPtr.Zero)
                SetCursor(cursor);
        }
    }

    static bool PointerHiddenByWindow()
    {
        foreach (var window in Open)
        {
            if (!window.IsVisible || window.Cursor != Cursors.None)
                continue;
            if (window.IsMouseOver || window.IsActive)
                return true;
        }
        return false;
    }

    static bool CursorIsShowing()
    {
        var info = new CursorInfo { CbSize = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info))
            return true;
        return (info.Flags & CursorShowing) != 0;
    }

    static void Repaint(Window window)
    {
        if (!window.IsVisible)
            return;
        window.InvalidateVisual();
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RdwInvalidate | RdwAllChildren | RdwUpdateNow | RdwFrame);
    }

    /// <summary>Счётчик ShowCursor общий. Если ушёл ниже нуля, стрелка есть, но её не рисуют.</summary>
    public static void EnsureShown()
    {
        if (Volatile.Read(ref _suspended) > 0 || EdgeCarryCue.Parked)
            return;
        int count = ShowCursor(true);
        int guard = 0;
        while (count < 0 && guard++ < 16)
            count = ShowCursor(true);
        if (count > 0)
            ShowCursor(false);
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetCursor();

    [DllImport("user32.dll")]
    static extern IntPtr SetCursor(IntPtr cursor);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadCursor(IntPtr instance, int name);

    [DllImport("user32.dll")]
    static extern int ShowCursor(bool show);

    [DllImport("user32.dll")]
    static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    struct CursorInfo
    {
        public int CbSize;
        public int Flags;
        public IntPtr Cursor;
        public int X;
        public int Y;
    }
}
