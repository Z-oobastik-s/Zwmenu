using System.Windows;
using System.Windows.Controls;

namespace Zwmenu.Overlay;

public sealed partial class CodeEditorWindow
{
    readonly CodeScrollRail _rail = new();

    void BindScrollRail()
    {
        _rail.Bind(ReadScroll, WriteScroll, SayScroll, WheelScroll);
        _edit.TextArea.TextView.ScrollOffsetChanged += (_, _) => _rail.Pulse();
        _edit.TextArea.TextView.VisualLinesChanged += (_, _) => _rail.Pulse();
        _edit.SizeChanged += (_, _) => _rail.Pulse();
        _plain.SizeChanged += (_, _) => _rail.Pulse();
        _plain.TextChanged += (_, _) => _rail.Pulse();
        _plain.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => _rail.Pulse()));
        SizeChanged += (_, _) => _rail.Pulse();
        Loaded += (_, _) => PulseScrollSoon();
    }

    void PulseScrollRail() => _rail.Pulse();

    void PulseScrollSoon()
    {
        _rail.Pulse();
        Dispatcher.BeginInvoke(PulseScrollRail, System.Windows.Threading.DispatcherPriority.Loaded);
        Dispatcher.BeginInvoke(PulseScrollRail, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    (double Offset, double Extent, double Viewport) ReadScroll()
    {
        if (_plain.Visibility == Visibility.Visible)
            return (_plain.VerticalOffset, _plain.ExtentHeight, _plain.ViewportHeight);
        return (_edit.VerticalOffset, _edit.ExtentHeight, _edit.ViewportHeight);
    }

    void WriteScroll(double offset)
    {
        if (_plain.Visibility == Visibility.Visible)
            _plain.ScrollToVerticalOffset(offset);
        else
            _edit.ScrollToVerticalOffset(offset);
    }

    string SayScroll(double offset)
    {
        if (_plain.Visibility == Visibility.Visible)
        {
            int lines = Math.Max(1, _plain.LineCount);
            double view = Math.Max(1, _plain.ViewportHeight);
            double extent = Math.Max(view, _plain.ExtentHeight);
            int line = 1 + (int)Math.Round((lines - 1) * Math.Clamp(offset / Math.Max(1, extent - view), 0, 1));
            return "Строка " + line + " из " + lines;
        }

        int total = Math.Max(1, _edit.Document?.LineCount ?? 1);
        int at = LineAtOffset(offset);
        return "Строка " + at + " из " + total;
    }

    int LineAtOffset(double offset)
    {
        var view = _edit.TextArea.TextView;
        try
        {
            if (view.VisualLinesValid && view.VisualLines.Count > 0)
                return view.VisualLines[0].FirstDocumentLine.LineNumber;
        }
        catch
        {
        }

        int total = Math.Max(1, _edit.Document?.LineCount ?? 1);
        var snap = ReadScroll();
        double max = Math.Max(1, snap.Extent - snap.Viewport);
        int line = 1 + (int)Math.Round((total - 1) * Math.Clamp(offset / max, 0, 1));
        return Math.Clamp(line, 1, total);
    }

    void WheelScroll(int delta)
    {
        int lines = Math.Max(1, SystemParameters.WheelScrollLines);
        double step = (_plain.Visibility == Visibility.Visible ? _plain.FontSize : _edit.FontSize) * 1.35;
        double next = ReadScroll().Offset - Math.Sign(delta) * lines * step * Math.Max(1, Math.Abs(delta) / 120.0);
        WriteScroll(Math.Max(0, next));
    }
}
