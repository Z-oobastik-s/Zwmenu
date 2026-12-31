using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Часы поверх стола. Размер окна всегда держит дату целиком.</summary>
sealed class ClockOverlayWindow : Window
{
    const int GwlExstyle = -20;
    const int WsExToolwindow = 0x00000080;
    const int WsExNoactivate = 0x08000000;

    readonly Border _panel;
    readonly Border _dateHit;
    readonly TextBlock _time;
    readonly TextBlock _date;
    readonly TextBlock _next;
    readonly DispatcherTimer _openCal = new() { Interval = TimeSpan.FromMilliseconds(220) };
    readonly DispatcherTimer _closeCal = new() { Interval = TimeSpan.FromMilliseconds(420) };
    ClockCalendarFlyout? _calendar;
    bool _calendarPinned;
    string _shownTime = "";
    string _shownDate = "";
    string _shownNext = "";
    bool _busyDate;
    bool _placeReady;

    public ClockOverlayWindow()
    {
        Title = "Часы";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        Focusable = false;
        Cursor = Cursors.SizeAll;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.WidthAndHeight;

        _time = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 44,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Cursor = Cursors.Hand
        };
        _date = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Cursor = Cursors.Hand
        };
        _dateHit = new Border
        {
            Background = Brushes.Transparent,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 1, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
            Child = _date
        };
        _next = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 12,
            Foreground = TemplateTheme.Brush(TemplateTheme.AccentText),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 220
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_time);
        stack.Children.Add(_dateHit);
        stack.Children.Add(_next);

        _panel = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 8, 16, 10),
            Child = stack,
            SnapsToDevicePixels = true
        };
        Content = _panel;

        TemplateTheme.Hint(_time, "Открыть будильники");
        TemplateTheme.Hint(_dateHit, "Наведи: календарь. Нажми: закрепить.");

        _openCal.Tick += (_, _) =>
        {
            _openCal.Stop();
            ShowCalendar(pin: false);
        };
        _closeCal.Tick += (_, _) =>
        {
            _closeCal.Stop();
            HideCalendar();
        };

        SourceInitialized += OnSource;
        Loaded += (_, _) =>
        {
            RestorePlace();
            _placeReady = true;
            ApplyLook();
            Refresh(force: true);
        };
        LocationChanged += (_, _) =>
        {
            if (!_placeReady)
                return;
            RememberPlace();
            ClockHost.SaveSoon();
            PlaceCalendar();
        };
        SizeChanged += (_, _) => PlaceCalendar();
        MouseLeftButtonDown += OnDrag;
        MouseLeave += (_, _) => RequestCalendarClose();
        _time.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            ClockHost.OpenBoard(0);
        };
        _dateHit.MouseEnter += (_, _) =>
        {
            _closeCal.Stop();
            if (_calendar is { IsVisible: true })
                return;
            _openCal.Stop();
            _openCal.Start();
        };
        _dateHit.MouseLeave += (_, _) =>
        {
            _openCal.Stop();
            RequestCalendarClose();
        };
        _dateHit.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            ShowCalendar(pin: true);
        };
        ContextMenu = BuildMenu();
        Closed += (_, _) =>
        {
            _openCal.Stop();
            _closeCal.Stop();
            try { _calendar?.Close(); } catch { /* календарь уже закрыт */ }
            _calendar = null;
        };
    }

    public void ApplyLook()
    {
        var settings = ClockHost.Settings;
        var factor = settings.ScalePercent / 100.0;
        _time.FontSize = Math.Max(14, 44 * factor);
        _date.FontSize = Math.Max(10, 24 * factor);
        _next.FontSize = Math.Max(9, 13 * factor);
        _next.MaxWidth = Math.Max(90, 220 * factor);
        var padX = Math.Max(5, 14 * factor);
        var padY = Math.Max(3, 7 * factor);
        _dateHit.Padding = new Thickness(Math.Max(4, 10 * factor), Math.Max(2, 4 * factor), Math.Max(4, 10 * factor), Math.Max(2, 4 * factor));
        _panel.Padding = new Thickness(padX, padY, padX, padY + 2);
        _panel.CornerRadius = new CornerRadius(Math.Max(6, 14 * factor));
        var fill = TemplateTheme.BgPanel;
        var alpha = (byte)Math.Clamp(255 - settings.TransparencyPercent * 255 / 100, 40, 255);
        _panel.Background = TemplateTheme.Brush(Color.FromArgb(alpha, fill.R, fill.G, fill.B));
        InvalidateMeasure();
        UpdateLayout();
        ClampToScreen();
    }

    public void Refresh(bool force)
    {
        var now = DateTime.Now;
        var settings = ClockHost.Settings;
        var time = settings.ShowSeconds ? now.ToString("HH:mm:ss") : now.ToString("HH:mm");
        var date = now.ToString("dd.MM.yyyy");
        var next = ClockMath.NextLabel(settings, now);
        bool busy = false;
        foreach (var task in settings.CalendarTasks)
        {
            if (task.IsEnabled && task.MatchesDate(now.Date))
            {
                busy = true;
                break;
            }
        }

        if (!force && time == _shownTime && date == _shownDate && next == _shownNext && busy == _busyDate)
            return;

        bool dateChanged = date != _shownDate;
        _shownTime = time;
        _shownDate = date;
        _shownNext = next;
        _busyDate = busy;
        _time.Text = time;
        _date.Text = date;
        _date.Visibility = Visibility.Visible;
        _date.Foreground = TemplateTheme.Brush(busy ? TemplateTheme.AccentText : TemplateTheme.Fg);
        _next.Text = next;
        _next.Visibility = string.IsNullOrWhiteSpace(next) ? Visibility.Collapsed : Visibility.Visible;
        if (_calendar is { IsVisible: true } && (force || dateChanged))
            _calendar.Rebuild();
    }

    public void HideCalendarNow()
    {
        _calendarPinned = false;
        _openCal.Stop();
        _closeCal.Stop();
        _calendar?.Hide();
    }

    void OnSource(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int style = GetWindowLong(hwnd, GwlExstyle);
        _ = SetWindowLong(hwnd, GwlExstyle, style | WsExToolwindow | WsExNoactivate);
    }

    void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.Handled)
            return;
        if (e.OriginalSource == _time || e.OriginalSource == _date || e.OriginalSource == _dateHit)
            return;
        try { DragMove(); } catch { /* окно уже закрыто */ }
        RememberPlace();
        ClockHost.SaveSoon();
    }

    void ShowCalendar(bool pin)
    {
        if (pin)
            _calendarPinned = true;
        _openCal.Stop();
        _closeCal.Stop();
        EnsureCalendar();
        if (_calendar == null)
            return;
        _calendar.Rebuild();
        if (!_calendar.IsVisible)
            _calendar.Show();
        _calendar.PlaceAgainst(this);
        _calendar.Topmost = true;
    }

    void EnsureCalendar()
    {
        if (_calendar != null)
            return;
        _calendar = new ClockCalendarFlyout();
        _calendar.MouseInside += () =>
        {
            _openCal.Stop();
            _closeCal.Stop();
        };
        _calendar.MouseOutside += RequestCalendarClose;
        _calendar.ClosedByUser += () =>
        {
            _calendarPinned = false;
            HideCalendar();
        };
        _calendar.Closed += (_, _) => _calendar = null;
    }

    void PlaceCalendar()
    {
        if (_calendar is { IsVisible: true })
            _calendar.PlaceAgainst(this);
    }

    void RequestCalendarClose()
    {
        if (_calendarPinned || _calendar?.HoldOpen == true)
            return;
        _closeCal.Stop();
        _closeCal.Start();
    }

    void HideCalendar()
    {
        if (_calendarPinned || _calendar == null)
            return;
        if (_calendar.HoldOpen || _calendar.IsMouseOver || _dateHit.IsMouseOver)
            return;
        _calendar.Hide();
    }

    ContextMenu BuildMenu()
    {
        var menu = new ContextMenu
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
        };
        menu.Items.Add(Item("Будильники", () => ClockHost.OpenBoard(0)));
        menu.Items.Add(Item("Календарь", () => ShowCalendar(pin: true)));
        menu.Items.Add(Item("Все задачи", () => ClockHost.OpenBoard(1)));
        menu.Items.Add(Item("Вид", () => ClockHost.OpenBoard(2)));
        menu.Items.Add(Item("Скрыть часы", ClockHost.ToggleOverlay));
        return menu;
    }

    static MenuItem Item(string text, Action click)
    {
        var item = new MenuItem
        {
            Header = text,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            Background = Brushes.Transparent
        };
        item.Click += (_, _) => click();
        return item;
    }

    void RestorePlace()
    {
        var settings = ClockHost.Settings;
        if (settings.WindowLeft is double left && settings.WindowTop is double top)
        {
            Left = left;
            Top = top;
            ClampToScreen();
            return;
        }

        var work = SystemParameters.WorkArea;
        Left = work.Right - 240;
        Top = work.Bottom - 140;
        RememberPlace();
    }

    void ClampToScreen()
    {
        double width = ActualWidth > 1 ? ActualWidth : 160;
        double height = ActualHeight > 1 ? ActualHeight : 80;
        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point((int)Left, (int)Top));
        var area = screen.WorkingArea;
        double scale = TrayPaint.ScaleAt(area.Left + 8, area.Top + 8);
        double left = area.Left / scale;
        double top = area.Top / scale;
        double right = area.Right / scale;
        double bottom = area.Bottom / scale;
        if (Left + width > right)
            Left = right - width;
        if (Top + height > bottom)
            Top = bottom - height;
        if (Left < left)
            Left = left;
        if (Top < top)
            Top = top;
    }

    void RememberPlace()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top))
            return;
        ClockHost.Settings.WindowLeft = Left;
        ClockHost.Settings.WindowTop = Top;
    }

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
