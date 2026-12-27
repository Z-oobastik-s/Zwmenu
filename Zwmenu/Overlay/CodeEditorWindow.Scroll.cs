using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;

namespace Zwmenu.Overlay;

public sealed partial class CodeEditorWindow
{
    readonly CodeScrollRail _rail = new();
    readonly DispatcherTimer _mapWait = new() { Interval = TimeSpan.FromMilliseconds(180) };
    bool _railQueued;
    bool _smoothOn;
    double _smoothTo;
    string[] _plainLines = [""];

    void BindScrollRail()
    {
        _rail.Bind(NavLines, NavSample, NavFirst, NavVisible, NavCaret, NavPreview, NavGo, SmoothWheel);
        _edit.TextArea.TextView.ScrollOffsetChanged += (_, _) => QueueRailPulse();
        _edit.SizeChanged += (_, _) => QueueRailPulse();
        _plain.SizeChanged += (_, _) => QueueRailPulse();
        _plain.TextChanged += (_, _) =>
        {
            CachePlainLines();
            QueueMapRebuild();
        };
        _plain.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => QueueRailPulse()));
        _plain.PreviewMouseWheel += OnPlainWheel;
        SizeChanged += (_, _) => QueueRailPulse();
        Loaded += (_, _) =>
        {
            CachePlainLines();
            _rail.Rebuild();
        };
        _mapWait.Tick += (_, _) =>
        {
            _mapWait.Stop();
            CachePlainLines();
            _rail.Rebuild();
        };
        _edit.TextArea.Caret.PositionChanged += (_, _) => QueueRailPulse();
    }

    void PulseScrollRail() => QueueRailPulse();

    void PulseScrollSoon()
    {
        CachePlainLines();
        _rail.Rebuild();
        Dispatcher.BeginInvoke(() => _rail.Pulse(), DispatcherPriority.Loaded);
    }

    void QueueRailPulse()
    {
        if (_railQueued)
            return;
        _railQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _railQueued = false;
            _rail.Pulse();
        }, DispatcherPriority.Render);
    }

    void QueueMapRebuild()
    {
        _mapWait.Stop();
        _mapWait.Start();
        QueueRailPulse();
    }

    bool PlainOn => _plain.Visibility == Visibility.Visible;

    int NavLines()
    {
        if (PlainOn)
            return Math.Max(1, _plainLines.Length);
        return Math.Max(1, _edit.Document?.LineCount ?? 1);
    }

    (int Indent, int Length, int Kind) NavSample(int line)
    {
        string text = NavPreview(line);
        int indent = 0;
        while (indent < text.Length && (text[indent] == ' ' || text[indent] == '\t'))
            indent++;
        int length = Math.Max(0, text.Length - indent);
        int kind = 0;
        if (length == 0)
            return (indent, 0, 0);
        char c = text[indent];
        if (c is '#' or ';' || (indent + 1 < text.Length && c == '/' && text[indent + 1] == '/'))
            kind = 1;
        else if (text.Contains(':'))
            kind = 2;
        return (indent, length, kind);
    }

    string NavPreview(int line)
    {
        if (PlainOn)
        {
            if (line < 1 || line > _plainLines.Length)
                return "";
            return _plainLines[line - 1];
        }

        var doc = _edit.Document;
        if (doc == null || line < 1 || line > doc.LineCount)
            return "";
        DocumentLine info = doc.GetLineByNumber(line);
        return doc.GetText(info);
    }

    int NavFirst()
    {
        if (PlainOn)
        {
            double lineH = Math.Max(1, _plain.FontSize * 1.35);
            return Math.Clamp(1 + (int)(_plain.VerticalOffset / lineH), 1, NavLines());
        }

        var view = _edit.TextArea.TextView;
        try
        {
            if (view.VisualLinesValid && view.VisualLines.Count > 0)
                return view.VisualLines[0].FirstDocumentLine.LineNumber;
        }
        catch
        {
        }

        return Math.Clamp(_edit.TextArea.Caret.Line, 1, NavLines());
    }

    int NavVisible()
    {
        if (PlainOn)
        {
            double lineH = Math.Max(1, _plain.FontSize * 1.35);
            return Math.Max(1, (int)Math.Ceiling(_plain.ViewportHeight / lineH));
        }

        var view = _edit.TextArea.TextView;
        try
        {
            if (view.VisualLinesValid && view.VisualLines.Count > 0)
                return view.VisualLines.Count;
        }
        catch
        {
        }

        double h = Math.Max(1, _edit.ViewportHeight);
        return Math.Max(1, (int)Math.Ceiling(h / Math.Max(1, _edit.FontSize * 1.35)));
    }

    int NavCaret()
    {
        if (PlainOn)
            return 1;
        return Math.Clamp(_edit.TextArea.Caret.Line, 1, NavLines());
    }

    void NavGo(int line, bool smooth)
    {
        line = Math.Clamp(line, 1, NavLines());
        if (PlainOn)
        {
            double lineH = Math.Max(1, _plain.FontSize * 1.35);
            double target = Math.Max(0, (line - 1) * lineH - _plain.ViewportHeight / 2);
            if (smooth)
                StartSmooth(target);
            else
                JumpOffset(target);
            return;
        }

        double y = 0;
        try
        {
            y = _edit.TextArea.TextView.GetVisualTopByDocumentLine(line);
        }
        catch
        {
            y = (line - 1) * _edit.FontSize * 1.35;
        }

        double to = Math.Max(0, y - _edit.ViewportHeight / 2);
        if (smooth)
            StartSmooth(to);
        else
            JumpOffset(to);
    }

    void OnPlainWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
            return;
        SmoothWheel(e.Delta);
        e.Handled = true;
    }

    void SmoothWheel(int delta)
    {
        double lineH = (PlainOn ? _plain.FontSize : _edit.FontSize) * 1.35;
        int lines = Math.Max(1, SystemParameters.WheelScrollLines);
        double step = Math.Sign(delta) * lines * lineH * Math.Max(1, Math.Abs(delta) / 120.0);
        double now = _smoothOn ? _smoothTo : ReadOffset();
        StartSmooth(now - step);
    }

    void StartSmooth(double target)
    {
        _smoothTo = ClampOffset(target);
        if (_smoothOn)
            return;
        _smoothOn = true;
        CompositionTarget.Rendering += OnSmoothFrame;
    }

    void OnSmoothFrame(object? sender, EventArgs e)
    {
        double cur = ReadOffset();
        double next = cur + (_smoothTo - cur) * 0.34;
        if (Math.Abs(_smoothTo - next) < 0.6)
        {
            JumpOffset(_smoothTo);
            StopSmooth();
            return;
        }

        JumpOffset(next);
    }

    void StopSmooth()
    {
        if (!_smoothOn)
            return;
        _smoothOn = false;
        CompositionTarget.Rendering -= OnSmoothFrame;
    }

    void JumpOffset(double offset)
    {
        offset = ClampOffset(offset);
        if (PlainOn)
            _plain.ScrollToVerticalOffset(offset);
        else
            _edit.ScrollToVerticalOffset(offset);
        QueueRailPulse();
    }

    double ReadOffset() => PlainOn ? _plain.VerticalOffset : _edit.VerticalOffset;

    double ClampOffset(double offset)
    {
        double extent = PlainOn ? _plain.ExtentHeight : _edit.ExtentHeight;
        double view = PlainOn ? _plain.ViewportHeight : _edit.ViewportHeight;
        double max = Math.Max(0, extent - view);
        return Math.Clamp(offset, 0, max);
    }

    void CachePlainLines()
    {
        string text = _plain.Text ?? "";
        _plainLines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (_plainLines.Length == 0)
            _plainLines = [""];
    }
}
