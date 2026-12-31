using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Часы поверх стола. Рисуются только когда минута или секунда реально сменились.</summary>
sealed class ClockOverlayWindow : Window
{
    const int GwlExstyle = -20;
    const int WsExToolwindow = 0x00000080;
    const int WsExNoactivate = 0x08000000;
    const double BaseWidth = 214;
    const double BaseHeight = 92;

    readonly Border _panel;
    readonly TextBlock _time;
    readonly TextBlock _date;
    readonly TextBlock _next;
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
        Width = BaseWidth;
        Height = BaseHeight;

        _time = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 40,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Cursor = Cursors.Hand
        };
        _date = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 14,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0),
            Cursor = Cursors.Hand
        };
        _next = new TextBlock
        {
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 11,
            Foreground = TemplateTheme.Brush(TemplateTheme.AccentText),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_time);
        stack.Children.Add(_date);
        stack.Children.Add(_next);

        _panel = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 8, 14, 8),
            Child = stack,
            SnapsToDevicePixels = true
        };
        Content = _panel;

        TemplateTheme.Hint(_time, "Открыть будильники");
        TemplateTheme.Hint(_date, "Открыть календарь");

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
        };
        MouseLeftButtonDown += OnDrag;
        _time.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            ClockHost.OpenBoard(0);
        };
        _date.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            ClockHost.OpenBoard(1);
        };
        ContextMenu = BuildMenu();
    }

    public void ApplyLook()
    {
        var settings = ClockHost.Settings;
        var factor = settings.ScalePercent / 100.0;
        Width = BaseWidth * factor;
        Height = BaseHeight * factor;
        _time.FontSize = 40 * factor;
        _date.FontSize = 14 * factor;
        _next.FontSize = 11 * factor;
        var fill = TemplateTheme.BgPanel;
        var alpha = (byte)Math.Clamp(255 - settings.TransparencyPercent * 255 / 100, 40, 255);
        _panel.Background = TemplateTheme.Brush(Color.FromArgb(alpha, fill.R, fill.G, fill.B));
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

        _shownTime = time;
        _shownDate = date;
        _shownNext = next;
        _busyDate = busy;
        _time.Text = time;
        _date.Text = date;
        _date.Foreground = TemplateTheme.Brush(busy ? TemplateTheme.AccentText : TemplateTheme.FgDim);
        _next.Text = next;
        _next.Visibility = string.IsNullOrWhiteSpace(next) ? Visibility.Collapsed : Visibility.Visible;
        Height = (string.IsNullOrWhiteSpace(next) ? 78 : BaseHeight) * (settings.ScalePercent / 100.0);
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
        if (e.OriginalSource == _time || e.OriginalSource == _date)
            return;
        try { DragMove(); } catch { /* окно уже закрыто */ }
        RememberPlace();
        ClockHost.SaveSoon();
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
        menu.Items.Add(Item("Календарь", () => ClockHost.OpenBoard(1)));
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
        Left = work.Right - Width - 18;
        Top = work.Bottom - Height - 14;
        RememberPlace();
    }

    void ClampToScreen()
    {
        var screen = System.Windows.Forms.Screen.FromPoint(
            new System.Drawing.Point((int)Left, (int)Top));
        var area = screen.WorkingArea;
        double scale = TrayPaint.ScaleAt(area.Left + 8, area.Top + 8);
        double left = area.Left / scale;
        double top = area.Top / scale;
        double right = area.Right / scale;
        double bottom = area.Bottom / scale;
        if (Left + Width > right)
            Left = right - Width;
        if (Top + Height > bottom)
            Top = bottom - Height;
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
