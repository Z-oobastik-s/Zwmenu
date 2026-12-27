using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace Zwmenu.Overlay;

/// <summary>Тёмная полоса справа у текста: видно место в файле и можно быстро прыгнуть.</summary>
sealed class CodeScrollRail : FrameworkElement
{
    const double RailWidth = 16;
    const double Pad = 3;
    const double MinThumb = 36;

    Func<(double Offset, double Extent, double Viewport)>? _read;
    Action<double>? _write;
    Func<double, string>? _say;
    Action<int>? _wheel;

    readonly Popup _chip = new();
    readonly TextBlock _chipText = new();
    bool _hot;
    bool _drag;
    double _grab;

    public CodeScrollRail()
    {
        Width = RailWidth;
        MinWidth = RailWidth;
        Focusable = false;
        Cursor = Cursors.Arrow;
        SnapsToDevicePixels = true;
        _chipText.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _chipText.FontSize = 12;
        _chipText.FontFamily = new FontFamily("Segoe UI");
        _chip.Placement = PlacementMode.Left;
        _chip.PlacementTarget = this;
        _chip.AllowsTransparency = true;
        _chip.StaysOpen = true;
        _chip.IsHitTestVisible = false;
        _chip.Child = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 5, 10, 5),
            Child = _chipText
        };
        MouseEnter += (_, _) => { _hot = true; InvalidateVisual(); };
        MouseLeave += (_, _) =>
        {
            if (_drag)
                return;
            _hot = false;
            InvalidateVisual();
        };
        SizeChanged += (_, _) => InvalidateVisual();
    }

    public void Bind(
        Func<(double Offset, double Extent, double Viewport)> read,
        Action<double> write,
        Func<double, string> say,
        Action<int> wheel)
    {
        _read = read;
        _write = write;
        _say = say;
        _wheel = wheel;
        Pulse();
    }

    public void Pulse()
    {
        InvalidateVisual();
        if (_drag)
            ShowChip();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 1 || h < 1)
            return;

        dc.DrawRectangle(TemplateTheme.Brush(Color.FromRgb(0x10, 0x13, 0x18)), null, new Rect(0, 0, w, h));
        dc.DrawRectangle(TemplateTheme.Brush(TemplateTheme.Border), null, new Rect(0, 0, 1, h));

        var thumb = ThumbRect();
        byte alpha = _drag ? (byte)0xF2 : _hot ? (byte)0xD0 : (byte)0x96;
        var fill = Color.FromArgb(alpha, TemplateTheme.AccentText.R, TemplateTheme.AccentText.G, TemplateTheme.AccentText.B);
        double inset = _hot || _drag ? 2 : 3;
        var box = new Rect(inset, thumb.Y, Math.Max(2, w - inset * 2), thumb.Height);
        dc.DrawRoundedRectangle(TemplateTheme.Brush(fill), null, box, 4, 4);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var thumb = ThumbRect();
        double y = e.GetPosition(this).Y;
        if (y >= thumb.Y && y <= thumb.Y + thumb.Height)
            _grab = y - thumb.Y;
        else
        {
            _grab = thumb.Height / 2;
            JumpTo(y);
        }

        _drag = true;
        _hot = true;
        CaptureMouse();
        ShowChip();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_drag)
            return;
        JumpTo(e.GetPosition(this).Y);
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
        _chip.IsOpen = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        if (!IsMouseOver)
            _hot = false;
        InvalidateVisual();
    }

    void JumpTo(double pointerY)
    {
        if (_read == null || _write == null)
            return;
        var snap = _read();
        double max = Math.Max(0, snap.Extent - snap.Viewport);
        if (max <= 0)
        {
            _write(0);
            Pulse();
            return;
        }

        var thumb = ThumbRect();
        double travel = Math.Max(0, TrackHeight() - thumb.Height);
        double top = pointerY - _grab;
        double t = travel <= 0 ? 0 : Math.Clamp((top - Pad) / travel, 0, 1);
        _write(t * max);
        Pulse();
        ShowChip();
    }

    void ShowChip()
    {
        if (_say == null || _read == null)
            return;
        var snap = _read();
        _chipText.Text = _say(snap.Offset);
        _chip.HorizontalOffset = -6;
        _chip.VerticalOffset = ThumbRect().Y;
        _chip.IsOpen = true;
    }

    Rect ThumbRect()
    {
        double h = ActualHeight;
        double track = TrackHeight();
        if (_read == null || track <= 0)
            return new Rect(Pad, Pad, 0, Math.Max(0, h - Pad * 2));

        var snap = _read();
        double extent = Math.Max(snap.Extent, 1);
        double view = Math.Clamp(snap.Viewport, 1, extent);
        double max = Math.Max(0, extent - view);
        double thumbH = max <= 0 ? track : Math.Clamp(track * view / extent, MinThumb, track);
        double travel = Math.Max(0, track - thumbH);
        double t = max <= 0 ? 0 : Math.Clamp(snap.Offset / max, 0, 1);
        return new Rect(Pad, Pad + travel * t, 0, thumbH);
    }

    double TrackHeight() => Math.Max(0, ActualHeight - Pad * 2);
}
