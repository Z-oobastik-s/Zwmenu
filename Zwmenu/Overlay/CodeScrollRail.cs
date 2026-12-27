using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;

namespace Zwmenu.Overlay;

/// <summary>Карта файла справа: видно весь текст, превью строк и быстрый переход.</summary>
sealed class CodeScrollRail : FrameworkElement
{
    public const double MapWidth = 92;

    static readonly SolidColorBrush MapBg = Freeze(Color.FromRgb(0x10, 0x13, 0x18));
    static readonly SolidColorBrush Edge = Freeze(TemplateTheme.Border);
    static readonly SolidColorBrush ViewFill = Freeze(Color.FromArgb(0x28, 0x2A, 0x32, 0x3A));
    static readonly SolidColorBrush ViewHot = Freeze(Color.FromArgb(0x3A, 0x34, 0x3E, 0x48));
    static readonly Pen ViewPen = FreezePen(Color.FromArgb(0x66, 0x3A, 0x44, 0x4E), 1);
    static readonly SolidColorBrush CaretMark = Freeze(Color.FromRgb(0x4A, 0x56, 0x60));
    static readonly SolidColorBrush HoverLine = Freeze(Color.FromArgb(0x55, 0x3A, 0x44, 0x4E));

    Func<int>? _lines;
    Func<int, (int Indent, int Length, int Kind)>? _sample;
    Func<int>? _first;
    Func<int>? _visible;
    Func<int>? _caret;
    Func<int, string>? _preview;
    Action<int, bool>? _go;
    Action<int>? _wheel;

    readonly Popup _previewPop = new();
    readonly TextBlock _previewHead = new();
    readonly StackPanel _previewBody = new();
    readonly List<TextBlock> _previewRows = new();

    WriteableBitmap? _map;
    byte[]? _pixels;
    int _mapLines = -1;
    int _mapW;
    int _mapH;
    bool _mapDirty = true;
    bool _hot;
    bool _drag;
    bool _built;
    int _hoverLine = -1;
    double _grab;

    public CodeScrollRail()
    {
        Width = MapWidth;
        MinWidth = MapWidth;
        Focusable = false;
        Cursor = Cursors.Arrow;
        ClipToBounds = true;
        SnapsToDevicePixels = true;

        _previewHead.Foreground = TemplateTheme.Brush(TemplateTheme.AccentText);
        _previewHead.FontSize = 12;
        _previewHead.Margin = new Thickness(10, 8, 10, 4);
        _previewHead.FontFamily = new FontFamily("Segoe UI");
        for (int i = 0; i < 11; i++)
        {
            var row = new TextBlock
            {
                FontFamily = CodeEditorWindow.CodeFont,
                FontSize = 12,
                Margin = new Thickness(10, 0, 10, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            CodeEditorWindow.PaintCodeText(row);
            _previewRows.Add(row);
            _previewBody.Children.Add(row);
        }

        var stack = new StackPanel();
        stack.Children.Add(_previewHead);
        stack.Children.Add(_previewBody);
        stack.Children.Add(new Border { Height = 8 });
        _previewPop.Placement = PlacementMode.Left;
        _previewPop.PlacementTarget = this;
        _previewPop.AllowsTransparency = true;
        _previewPop.StaysOpen = true;
        _previewPop.IsHitTestVisible = false;
        _previewPop.Child = new Border
        {
            Width = 420,
            Background = TemplateTheme.Brush(Color.FromArgb(0xF4, 0x12, 0x16, 0x1C)),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = stack
        };

        MouseEnter += (_, _) => { _hot = true; InvalidateVisual(); };
        MouseLeave += (_, _) =>
        {
            if (_drag)
                return;
            _hot = false;
            _hoverLine = -1;
            _previewPop.IsOpen = false;
            InvalidateVisual();
        };
        SizeChanged += (_, _) =>
        {
            _mapDirty = true;
            InvalidateVisual();
        };
    }

    public void Bind(
        Func<int> lines,
        Func<int, (int Indent, int Length, int Kind)> sample,
        Func<int> first,
        Func<int> visible,
        Func<int> caret,
        Func<int, string> preview,
        Action<int, bool> go,
        Action<int> wheel)
    {
        _lines = lines;
        _sample = sample;
        _first = first;
        _visible = visible;
        _caret = caret;
        _preview = preview;
        _go = go;
        _wheel = wheel;
        Rebuild();
    }

    public void Pulse()
    {
        InvalidateVisual();
        if (_previewPop.IsOpen && _hoverLine > 0)
            FillPreview(_hoverLine);
    }

    public void Rebuild()
    {
        _mapDirty = true;
        _mapLines = -1;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 1 || h < 1)
            return;

        EnsureMap();
        if (_map != null)
            dc.DrawImage(_map, new Rect(0, 0, w, h));
        else
            dc.DrawRectangle(MapBg, null, new Rect(0, 0, w, h));

        dc.DrawRectangle(Edge, null, new Rect(0, 0, 1, h));

        var view = ViewRect();
        dc.DrawRectangle(_hot || _drag ? ViewHot : ViewFill, ViewPen, view);

        int caret = _caret?.Invoke() ?? 0;
        int total = Math.Max(1, _lines?.Invoke() ?? 1);
        if (caret > 0)
        {
            double y = LineY(caret, total, h);
            dc.DrawRectangle(CaretMark, null, new Rect(1, y, w - 1, 1.5));
        }

        if (_hoverLine > 0)
        {
            double y = LineY(_hoverLine, total, h);
            dc.DrawRectangle(HoverLine, null, new Rect(1, y, w - 1, 2));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        double y = e.GetPosition(this).Y;
        int line = LineAt(y);
        if (line != _hoverLine)
        {
            _hoverLine = line;
            FillPreview(line);
            InvalidateVisual();
        }

        if (_drag)
        {
            Scrub(y);
            e.Handled = true;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var view = ViewRect();
        double y = e.GetPosition(this).Y;
        if (y >= view.Y && y <= view.Y + view.Height)
            _grab = y - view.Y;
        else
        {
            _grab = view.Height / 2;
            Jump(LineAt(y), true);
        }

        _drag = true;
        _hot = true;
        CaptureMouse();
        FillPreview(LineAt(y));
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        _wheel?.Invoke(e.Delta);
        Pulse();
        e.Handled = true;
    }

    void EndDrag()
    {
        if (!_drag)
            return;
        _drag = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        if (!IsMouseOver)
        {
            _hot = false;
            _hoverLine = -1;
            _previewPop.IsOpen = false;
        }
        InvalidateVisual();
    }

    void Scrub(double pointerY)
    {
        var view = ViewRect();
        double y = pointerY - _grab + view.Height / 2;
        Jump(LineAt(y), false);
        FillPreview(LineAt(pointerY));
    }

    void Jump(int line, bool smooth)
    {
        _go?.Invoke(line, smooth);
        Pulse();
    }

    void FillPreview(int line)
    {
        if (_preview == null || _lines == null)
            return;
        int total = Math.Max(1, _lines());
        line = Math.Clamp(line, 1, total);
        _hoverLine = line;
        _previewHead.Text = "Строка " + line + " из " + total;
        int start = Math.Clamp(line - 5, 1, total);
        for (int i = 0; i < _previewRows.Count; i++)
        {
            int at = start + i;
            var row = _previewRows[i];
            if (at > total)
            {
                row.Text = "";
                continue;
            }

            string text = _preview(at);
            if (text.Length > 90)
                text = text[..90];
            row.Text = at.ToString().PadLeft(4) + "  " + text;
            bool on = at == line;
            row.Foreground = TemplateTheme.Brush(on ? TemplateTheme.AccentText : TemplateTheme.Fg);
            row.Background = on ? TemplateTheme.Brush(Color.FromArgb(0x33, 0x2A, 0x32, 0x3A)) : Brushes.Transparent;
        }

        _previewPop.HorizontalOffset = -8;
        _previewPop.VerticalOffset = Math.Max(0, LineY(line, total, ActualHeight) - 70);
        _previewPop.IsOpen = true;
    }

    void EnsureMap()
    {
        int w = Math.Max(1, (int)Math.Ceiling(ActualWidth));
        int h = Math.Max(1, (int)Math.Ceiling(ActualHeight));
        int lines = Math.Max(1, _lines?.Invoke() ?? 1);
        if (!_mapDirty && _built && _map != null && _mapW == w && _mapH == h && _mapLines == lines)
            return;
        BuildMap(w, h, lines);
    }

    void BuildMap(int w, int h, int lines)
    {
        if (_sample == null)
            return;
        if (_map == null || _mapW != w || _mapH != h)
        {
            _map = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            _pixels = new byte[w * h * 4];
            _mapW = w;
            _mapH = h;
        }

        var px = _pixels!;
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = 0x18;
            px[i + 1] = 0x13;
            px[i + 2] = 0x10;
            px[i + 3] = 0xFF;
        }

        int maxBar = Math.Max(8, w - 8);
        bool roomy = h >= lines * 2;
        for (int y = 0; y < h; y++)
        {
            int line = 1 + (int)((long)y * lines / h);
            if (line > lines)
                line = lines;
            if (roomy)
            {
                int y0 = (int)((long)(line - 1) * h / lines);
                int y1 = (int)((long)line * h / lines);
                if (y >= y1 - 1 && y1 - y0 > 1)
                    continue;
            }

            var sample = _sample(line);
            if (sample.Length <= 0)
                continue;

            int indent = Math.Clamp(sample.Indent, 0, 20);
            int len = Math.Clamp(sample.Length, 1, 72);
            int x0 = 5 + indent;
            int bar = Math.Clamp(10 + len, 10, Math.Max(10, maxBar - x0));
            byte b, g, r;
            if (sample.Kind == 1)
            {
                b = 0x2A; g = 0x32; r = 0x2E;
            }
            else if (sample.Kind == 2)
            {
                b = 0x34; g = 0x3C; r = 0x38;
            }
            else
            {
                b = 0x3A; g = 0x40; r = 0x46;
            }

            int row = y * w * 4;
            for (int x = x0; x < x0 + bar && x < w - 3; x++)
            {
                int at = row + x * 4;
                px[at] = b;
                px[at + 1] = g;
                px[at + 2] = r;
                px[at + 3] = 0xFF;
            }
        }

        _map!.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
        _mapLines = lines;
        _mapDirty = false;
        _built = true;
    }

    Rect ViewRect()
    {
        double h = ActualHeight;
        double w = ActualWidth;
        int total = Math.Max(1, _lines?.Invoke() ?? 1);
        int first = Math.Clamp(_first?.Invoke() ?? 1, 1, total);
        int vis = Math.Max(1, _visible?.Invoke() ?? 1);
        double y1 = (first - 1) * h / total;
        double y2 = Math.Min(h, (first - 1 + vis) * h / total);
        if (y2 - y1 < 10)
            y2 = Math.Min(h, y1 + 10);
        return new Rect(1, y1, Math.Max(1, w - 2), Math.Max(8, y2 - y1));
    }

    int LineAt(double y)
    {
        int total = Math.Max(1, _lines?.Invoke() ?? 1);
        double h = Math.Max(1, ActualHeight);
        int line = 1 + (int)(Math.Clamp(y, 0, h - 0.01) / h * total);
        return Math.Clamp(line, 1, total);
    }

    static double LineY(int line, int total, double h) =>
        Math.Clamp((line - 0.5) * h / Math.Max(1, total), 0, Math.Max(0, h - 2));

    static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Pen FreezePen(Color c, double thickness)
    {
        var p = new Pen(Freeze(c), thickness);
        p.Freeze();
        return p;
    }
}
