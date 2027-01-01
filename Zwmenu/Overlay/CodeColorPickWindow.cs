using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Zwmenu.Services;
using Image = System.Windows.Controls.Image;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Свой выбор цвета: поле оттенка, полоса тона и готовые образцы.</summary>
sealed class CodeColorPickWindow : Window
{
    readonly Image _sv = new() { Width = 220, Height = 220, Stretch = Stretch.Fill, Cursor = Cursors.Cross };
    readonly Image _hueBar = new() { Width = 18, Height = 220, Stretch = Stretch.Fill, Cursor = Cursors.Hand };
    readonly Border _svMark = Mark();
    readonly Border _hueMark = new()
    {
        Width = 22,
        Height = 4,
        CornerRadius = new CornerRadius(2),
        BorderBrush = Brushes.White,
        BorderThickness = new Thickness(1),
        Background = Brushes.Black,
        IsHitTestVisible = false,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center
    };
    readonly Border _preview = new() { Width = 48, Height = 48, CornerRadius = new CornerRadius(8), BorderBrush = TemplateTheme.Brush(TemplateTheme.Border), BorderThickness = new Thickness(1) };
    readonly TextBox _hex = TemplateTheme.Field();
    readonly TextBlock _rgb = new();
    readonly WriteableBitmap _svBmp = new(220, 220, 96, 96, PixelFormats.Bgra32, null);
    readonly WriteableBitmap _hueBmp = new(18, 220, 96, 96, PixelFormats.Bgra32, null);
    double _h;
    double _s = 1;
    double _v = 1;
    bool _dragSv;
    bool _dragHue;
    bool _mute;

    public string Hex { get; private set; } = "#ECEFF3";

    public CodeColorPickWindow(string? start)
    {
        Title = "Цвет";
        Width = 420;
        Height = 600;
        MinWidth = 400;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        TemplateTheme.ApplyChrome(this);
        if (CodeLookStore.TryColor(start, out var now))
            SetRgb(now, false);
        else
            SetRgb(Color.FromRgb(0xEC, 0xEF, 0xF3), false);

        var root = new DockPanel();
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(Hint("Тяните по полю, чтобы выбрать насыщенность и яркость. Полоса справа меняет тон."));

        var pick = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        var hueBox = new Grid { Width = 22, Height = 220, Margin = new Thickness(10, 0, 0, 0) };
        _hueBar.Source = _hueBmp;
        _hueBar.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        hueBox.Children.Add(_hueBar);
        hueBox.Children.Add(_hueMark);
        DockPanel.SetDock(hueBox, Dock.Right);
        pick.Children.Add(hueBox);
        var svBox = new Grid { Width = 220, Height = 220 };
        _sv.Source = _svBmp;
        svBox.Children.Add(_sv);
        svBox.Children.Add(_svMark);
        pick.Children.Add(svBox);
        stack.Children.Add(pick);

        var meta = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(_preview, Dock.Left);
        _preview.Margin = new Thickness(0, 0, 10, 0);
        meta.Children.Add(_preview);
        var fields = new StackPanel();
        fields.Children.Add(_hex);
        _rgb.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _rgb.Margin = new Thickness(0, 6, 0, 0);
        _rgb.FontSize = 12;
        fields.Children.Add(_rgb);
        meta.Children.Add(fields);
        stack.Children.Add(meta);

        stack.Children.Add(Label("Готовые цвета"));
        stack.Children.Add(Swatches());

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(TemplateTheme.Pill("Готово", Accept, accent: true));
        var cancel = TemplateTheme.Pill("Отмена", () => { DialogResult = false; Close(); });
        cancel.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(cancel);
        stack.Children.Add(buttons);

        root.Children.Add(stack);
        Content = root;

        _sv.MouseLeftButtonDown += (_, e) => { _dragSv = true; _sv.CaptureMouse(); MoveSv(e); };
        _sv.MouseMove += (_, e) => { if (_dragSv) MoveSv(e); };
        _sv.MouseLeftButtonUp += (_, _) => { _dragSv = false; _sv.ReleaseMouseCapture(); };
        _hueBar.MouseLeftButtonDown += (_, e) => { _dragHue = true; _hueBar.CaptureMouse(); MoveHue(e); };
        _hueBar.MouseMove += (_, e) => { if (_dragHue) MoveHue(e); };
        _hueBar.MouseLeftButtonUp += (_, _) => { _dragHue = false; _hueBar.ReleaseMouseCapture(); };
        _hex.LostFocus += (_, _) => ReadHex();
        _hex.TextChanged += (_, _) =>
        {
            if (!_mute)
                ReadHex();
        };
        PaintHue();
        PaintSv();
        ShowCurrent();
    }

    void Accept()
    {
        DialogResult = true;
        Close();
    }

    void MoveSv(MouseEventArgs e)
    {
        var p = e.GetPosition(_sv);
        _s = Math.Clamp(p.X / Math.Max(1, _sv.ActualWidth), 0, 1);
        _v = 1 - Math.Clamp(p.Y / Math.Max(1, _sv.ActualHeight), 0, 1);
        ShowCurrent();
    }

    void MoveHue(MouseEventArgs e)
    {
        var p = e.GetPosition(_hueBar);
        _h = Math.Clamp(p.Y / Math.Max(1, _hueBar.ActualHeight), 0, 1) * 360;
        PaintSv();
        ShowCurrent();
    }

    void ReadHex()
    {
        if (CodeLookStore.TryColor(_hex.Text, out var color))
            SetRgb(color, true);
    }

    void SetRgb(Color color, bool paint)
    {
        ToHsv(color, out _h, out _s, out _v);
        if (paint)
            PaintSv();
        ShowCurrent();
    }

    void ShowCurrent()
    {
        var color = FromHsv(_h, _s, _v);
        Hex = CodeLookStore.Hex(color);
        _preview.Background = TemplateTheme.Brush(color);
        _svMark.Margin = new Thickness(_s * 220 - 7, (1 - _v) * 220 - 7, 0, 0);
        _svMark.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        _svMark.VerticalAlignment = VerticalAlignment.Top;
        _hueMark.Margin = new Thickness(0, _h / 360 * 220 - 2, 0, 0);
        _hueMark.VerticalAlignment = VerticalAlignment.Top;
        if (!_mute)
        {
            _mute = true;
            _hex.Text = Hex;
            _mute = false;
        }
        _rgb.Text = "Красный " + color.R + ", зелёный " + color.G + ", синий " + color.B;
    }

    void PaintHue()
    {
        int w = _hueBmp.PixelWidth;
        int h = _hueBmp.PixelHeight;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            var c = FromHsv(y * 360.0 / Math.Max(1, h - 1), 1, 1);
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = c.B;
                px[i + 1] = c.G;
                px[i + 2] = c.R;
                px[i + 3] = 255;
            }
        }
        _hueBmp.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
    }

    void PaintSv()
    {
        int w = _svBmp.PixelWidth;
        int h = _svBmp.PixelHeight;
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            double v = 1 - y / (double)Math.Max(1, h - 1);
            for (int x = 0; x < w; x++)
            {
                double s = x / (double)Math.Max(1, w - 1);
                var c = FromHsv(_h, s, v);
                int i = (y * w + x) * 4;
                px[i] = c.B;
                px[i + 1] = c.G;
                px[i + 2] = c.R;
                px[i + 3] = 255;
            }
        }
        _svBmp.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
    }

    WrapPanel Swatches()
    {
        var wrap = new WrapPanel();
        string[] colors =
        [
            "#7A828C", "#7EC8E3", "#E6C07B", "#D7A07A", "#B5CEA8", "#C586C0", "#569CD6", "#6EE0C4",
            "#ECEFF3", "#0C0E12", "#FF5555", "#FFAA00", "#FFFF55", "#55FF55", "#55FFFF", "#5555FF",
            "#FF55FF", "#FFFFFF", "#000000", "#F4F1EA", "#2A2E33", "#00E5FF", "#FFE082", "#69F0AE"
        ];
        foreach (string hex in colors)
        {
            if (!CodeLookStore.TryColor(hex, out var color))
                continue;
            var chip = new Border
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = new CornerRadius(5),
                Background = TemplateTheme.Brush(color),
                BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = hex
            };
            chip.MouseLeftButtonUp += (_, _) => SetRgb(color, true);
            wrap.Children.Add(chip);
        }
        return wrap;
    }

    static void ToHsv(Color color, out double h, out double s, out double v)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        h = 0;
        if (d > 0.00001)
        {
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * (((b - r) / d) + 2);
            else h = 60 * (((r - g) / d) + 4);
        }
        if (h < 0) h += 360;
        s = max <= 0 ? 0 : d / max;
        v = max;
    }

    static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    static Border Mark() => new()
    {
        Width = 14,
        Height = 14,
        CornerRadius = new CornerRadius(7),
        BorderBrush = Brushes.White,
        BorderThickness = new Thickness(2),
        Background = Brushes.Transparent,
        IsHitTestVisible = false
    };

    static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        Margin = new Thickness(0, 12, 0, 6),
        FontSize = 12
    };

    static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        FontSize = 12
    };
}
