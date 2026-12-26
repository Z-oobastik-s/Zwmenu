using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace Zwmenu.Services;

public readonly record struct CaretSpot(int Anchor, int Caret)
{
    public int Start => Math.Min(Anchor, Caret);
    public int End => Math.Max(Anchor, Caret);
    public int Length => End - Start;
}

/// <summary>Несколько курсоров: Ctrl щелчок, Ctrl выделение, набор и удаление сразу во всех местах.</summary>
public sealed class CodeMultiCaret : IBackgroundRenderer
{
    readonly List<CaretSpot> _extra = new();
    TextEditor? _edit;
    bool _drag;
    int _dragAnchor;
    bool _mute;

    public KnownLayer Layer => KnownLayer.Selection;
    public int ExtraCount => _extra.Count;
    public bool Active => _extra.Count > 0;

    public void Attach(TextEditor edit)
    {
        _edit = edit;
        edit.TextArea.TextView.BackgroundRenderers.Add(this);
        edit.TextArea.PreviewMouseLeftButtonDown += OnDown;
        edit.TextArea.PreviewMouseMove += OnMove;
        edit.TextArea.PreviewMouseLeftButtonUp += OnUp;
        edit.TextArea.TextEntering += OnTextEntering;
        edit.TextArea.PreviewKeyDown += OnKey;
        edit.TextArea.SelectionChanged += (_, _) =>
        {
            if (!_mute && Keyboard.Modifiers != ModifierKeys.Control && !_drag)
            {
                // обычное выделение без Ctrl оставляет основной курсор, лишние живут пока не кликнули без Ctrl
            }
        };
    }

    public void Clear()
    {
        _extra.Clear();
        _drag = false;
        Redraw();
    }

    public IReadOnlyList<CaretSpot> All()
    {
        var list = new List<CaretSpot>(_extra);
        if (_edit != null)
            list.Add(Primary());
        return Normalize(list);
    }

    public void AddNextOccurrence()
    {
        if (_edit?.Document == null)
            return;
        if (_edit.SelectionLength == 0)
        {
            var bounds = WordBounds();
            if (bounds.Len == 0)
                return;
            Select(bounds.At, bounds.Len);
            Redraw();
            return;
        }
        string word = CurrentWord();
        if (word.Length == 0)
            return;
        var hits = CodeCheck.FindHits(_edit.Text, word, matchCase: true, wholeWord: true, regex: false);
        if (hits.Count == 0)
            return;
        var taken = new HashSet<int>(All().Select(s => s.Start));
        int from = _edit.SelectionStart + _edit.SelectionLength;
        CodeHit pick = hits.FirstOrDefault(h => h.At >= from && !taken.Contains(h.At));
        if (pick.Len == 0 && !hits.Any(h => h.At == pick.At && h.Len == pick.Len && !taken.Contains(h.At)))
            pick = hits.FirstOrDefault(h => !taken.Contains(h.At));
        if (pick.Len == 0 || taken.Contains(pick.At))
            return;
        PushPrimary();
        Select(pick.At, pick.Len);
        Redraw();
    }

    public void SelectAllOccurrences()
    {
        if (_edit == null)
            return;
        string word = CurrentWord();
        if (word.Length == 0)
            return;
        var hits = CodeCheck.FindHits(_edit.Text, word, matchCase: true, wholeWord: true, regex: false);
        if (hits.Count == 0)
            return;
        _extra.Clear();
        for (int i = 0; i < hits.Count - 1; i++)
            _extra.Add(new CaretSpot(hits[i].At, hits[i].At + hits[i].Len));
        var last = hits[^1];
        Select(last.At, last.Len);
        Redraw();
    }

    public void AddVertical(int dir)
    {
        if (_edit?.Document == null)
            return;
        var caret = _edit.TextArea.Caret;
        int line = caret.Line + dir;
        if (line < 1 || line > _edit.Document.LineCount)
            return;
        PushPrimary();
        var target = _edit.Document.GetLineByNumber(line);
        int col = Math.Min(caret.Column, target.Length + 1);
        _edit.CaretOffset = target.Offset + col - 1;
        _edit.TextArea.ClearSelection();
        Redraw();
    }

    public bool HandleText(string text)
    {
        if (_edit?.Document == null || !Active || string.IsNullOrEmpty(text))
            return false;
        Apply(text, delete: false, backspace: false);
        return true;
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (!textView.VisualLinesValid || _extra.Count == 0)
            return;
        var sel = TemplateBrush();
        var caretPen = new System.Windows.Media.Pen(new SolidColorBrush(Color.FromRgb(0xE6, 0xEB, 0xF0)), 1.2);
        caretPen.Freeze();
        foreach (var spot in _extra)
        {
            if (spot.Length > 0)
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = spot.Start, Length = spot.Length }))
                    drawingContext.DrawRectangle(sel, null, rect);
            }
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = Math.Clamp(spot.Caret, 0, Math.Max(0, textView.Document?.TextLength ?? 0)), Length = 0 }))
            {
                drawingContext.DrawLine(caretPen, new Point(rect.Left, rect.Top), new Point(rect.Left, rect.Bottom));
            }
            if (spot.Length == 0)
            {
                var line = textView.Document?.GetLineByOffset(Math.Clamp(spot.Caret, 0, textView.Document.TextLength));
                if (line != null)
                {
                    var visual = textView.GetVisualPosition(new TextViewPosition(line.LineNumber, spot.Caret - line.Offset + 1), VisualYPosition.LineTop);
                    var bottom = textView.GetVisualPosition(new TextViewPosition(line.LineNumber, spot.Caret - line.Offset + 1), VisualYPosition.LineBottom);
                    drawingContext.DrawLine(caretPen, visual - textView.ScrollOffset, bottom - textView.ScrollOffset);
                }
            }
        }
    }

    void OnDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_edit == null || Keyboard.Modifiers != ModifierKeys.Control)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control)
                Clear();
            return;
        }
        int? at = OffsetAt(e);
        if (at == null)
            return;
        PushPrimary();
        _drag = true;
        _dragAnchor = at.Value;
        _edit.CaretOffset = at.Value;
        _edit.TextArea.ClearSelection();
        _edit.TextArea.CaptureMouse();
        e.Handled = true;
        Redraw();
    }

    void OnMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_drag || _edit == null || e.LeftButton != MouseButtonState.Pressed)
            return;
        int? at = OffsetAt(e);
        if (at == null)
            return;
        _mute = true;
        _edit.Select(Math.Min(_dragAnchor, at.Value), Math.Abs(at.Value - _dragAnchor));
        _edit.CaretOffset = at.Value;
        _mute = false;
        e.Handled = true;
    }

    void OnUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_drag)
            return;
        _drag = false;
        _edit?.TextArea.ReleaseMouseCapture();
        e.Handled = true;
        Redraw();
    }

    void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (!Active || string.IsNullOrEmpty(e.Text))
            return;
        Apply(e.Text, delete: false, backspace: false);
        e.Handled = true;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (!Active || _edit == null)
            return;
        if (e.Key == Key.Escape)
        {
            Clear();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift))
            return;
        if (e.Key == Key.Back)
        {
            Apply("", delete: true, backspace: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            Apply("", delete: true, backspace: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Apply("\n", delete: false, backspace: false);
            e.Handled = true;
        }
        else if (e.Key == Key.Tab)
        {
            Apply("  ", delete: false, backspace: false);
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
        {
            MoveAll(e.Key, Keyboard.Modifiers == ModifierKeys.Shift);
            e.Handled = true;
        }
    }

    void Apply(string insert, bool delete, bool backspace)
    {
        if (_edit?.Document == null)
            return;
        var spots = All().OrderBy(s => s.Start).ToList();
        _edit.Document.BeginUpdate();
        try
        {
            int delta = 0;
            var next = new List<CaretSpot>();
            foreach (var spot in spots)
            {
                int start = spot.Start + delta;
                int end = spot.End + delta;
                if (delete && start == end)
                {
                    if (backspace && start > 0)
                    {
                        start--;
                    }
                    else if (!backspace && end < _edit.Document.TextLength)
                    {
                        end++;
                    }
                }
                start = Math.Clamp(start, 0, _edit.Document.TextLength);
                end = Math.Clamp(end, start, _edit.Document.TextLength);
                string put = insert;
                int caret = start + put.Length;
                int anchor = caret;
                if (!delete && insert.Length == 1)
                {
                    char typed = insert[0];
                    char close = CloserOf(typed);
                    if (spot.Length == 0 && IsCloser(typed) && end < _edit.Document.TextLength && _edit.Document.GetCharAt(end) == typed)
                    {
                        put = "";
                        caret = end + 1;
                        anchor = caret;
                    }
                    else if (close != '\0' && spot.Length > 0)
                    {
                        string inner = _edit.Document.GetText(start, end - start);
                        put = typed + inner + close;
                        anchor = start + 1;
                        caret = start + 1 + inner.Length;
                    }
                    else if ((typed == '"' || typed == '\'') && InsideOpenQuote(typed, start))
                    {
                        put = typed.ToString();
                        caret = start + 1;
                        anchor = caret;
                    }
                    else if (close != '\0' && ShouldOpenPair(typed, start))
                    {
                        put = string.Concat(typed, close);
                        caret = start + 1;
                        anchor = caret;
                    }
                }
                _edit.Document.Replace(start, end - start, put);
                next.Add(new CaretSpot(anchor, caret));
                delta += put.Length - (end - start);
            }
            Restore(next);
        }
        finally
        {
            _edit.Document.EndUpdate();
        }
        Redraw();
    }

    void MoveAll(Key key, bool keepSel)
    {
        if (_edit?.Document == null)
            return;
        var next = new List<CaretSpot>();
        foreach (var spot in All())
        {
            int caret = MoveOne(spot.Caret, key);
            int anchor = keepSel ? spot.Anchor : caret;
            next.Add(new CaretSpot(anchor, caret));
        }
        Restore(Normalize(next));
        Redraw();
    }

    int MoveOne(int offset, Key key)
    {
        var doc = _edit!.Document;
        offset = Math.Clamp(offset, 0, doc.TextLength);
        var line = doc.GetLineByOffset(offset);
        return key switch
        {
            Key.Left => Math.Max(0, offset - 1),
            Key.Right => Math.Min(doc.TextLength, offset + 1),
            Key.Home => line.Offset,
            Key.End => line.EndOffset,
            Key.Up => MoveLine(line.LineNumber - 1, offset - line.Offset),
            Key.Down => MoveLine(line.LineNumber + 1, offset - line.Offset),
            _ => offset
        };
    }

    int MoveLine(int lineNumber, int col)
    {
        var doc = _edit!.Document;
        if (lineNumber < 1 || lineNumber > doc.LineCount)
            return _edit.CaretOffset;
        var line = doc.GetLineByNumber(lineNumber);
        return line.Offset + Math.Min(col, line.Length);
    }

    void Restore(IReadOnlyList<CaretSpot> spots)
    {
        if (_edit == null || spots.Count == 0)
            return;
        _extra.Clear();
        for (int i = 0; i < spots.Count - 1; i++)
            _extra.Add(Clamp(spots[i]));
        var primary = Clamp(spots[^1]);
        _mute = true;
        if (primary.Length == 0)
        {
            _edit.TextArea.ClearSelection();
            _edit.CaretOffset = primary.Caret;
        }
        else
        {
            _edit.Select(primary.Start, primary.Length);
            _edit.CaretOffset = primary.Caret;
        }
        _mute = false;
    }

    CaretSpot Clamp(CaretSpot spot)
    {
        int len = _edit?.Document?.TextLength ?? 0;
        return new CaretSpot(Math.Clamp(spot.Anchor, 0, len), Math.Clamp(spot.Caret, 0, len));
    }

    void PushPrimary()
    {
        var primary = Primary();
        if (_extra.Any(s => s.Start == primary.Start && s.End == primary.End))
            return;
        _extra.Add(primary);
    }

    CaretSpot Primary()
    {
        if (_edit == null)
            return new CaretSpot(0, 0);
        if (_edit.SelectionLength > 0)
            return new CaretSpot(_edit.SelectionStart, _edit.SelectionStart + _edit.SelectionLength);
        return new CaretSpot(_edit.CaretOffset, _edit.CaretOffset);
    }

    void Select(int at, int len)
    {
        if (_edit == null)
            return;
        _mute = true;
        _edit.Select(at, len);
        _edit.CaretOffset = at + len;
        _mute = false;
        _edit.ScrollTo(_edit.Document.GetLineByOffset(at).LineNumber, 0);
    }

    string CurrentWord()
    {
        if (_edit == null)
            return "";
        if (_edit.SelectionLength > 0)
            return _edit.SelectedText;
        var bounds = WordBounds();
        return bounds.Len == 0 ? "" : _edit.Document.GetText(bounds.At, bounds.Len);
    }

    CodeHit WordBounds()
    {
        if (_edit?.Document == null)
            return new CodeHit(0, 0);
        int caret = _edit.CaretOffset;
        string text = _edit.Text;
        int a = caret;
        int b = caret;
        while (a > 0 && IsWord(text[a - 1]))
            a--;
        while (b < text.Length && IsWord(text[b]))
            b++;
        return new CodeHit(a, b - a);
    }

    int? OffsetAt(System.Windows.Input.MouseEventArgs e)
    {
        if (_edit == null)
            return null;
        var point = e.GetPosition(_edit.TextArea.TextView);
        point.X += _edit.TextArea.TextView.ScrollOffset.X;
        point.Y += _edit.TextArea.TextView.ScrollOffset.Y;
        var pos = _edit.TextArea.TextView.GetPosition(point);
        if (pos == null)
            return null;
        return _edit.Document.GetOffset(pos.Value.Location);
    }

    void Redraw() => _edit?.TextArea.TextView.Redraw();

    static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';

    static List<CaretSpot> Normalize(List<CaretSpot> spots)
    {
        return spots
            .Select(s => s)
            .OrderBy(s => s.Start)
            .ThenBy(s => s.End)
            .Aggregate(new List<CaretSpot>(), (acc, spot) =>
            {
                if (acc.Count > 0 && spot.Start <= acc[^1].End)
                {
                    var last = acc[^1];
                    acc[^1] = new CaretSpot(Math.Min(last.Start, spot.Start), Math.Max(last.End, spot.End));
                }
                else
                    acc.Add(spot);
                return acc;
            });
    }

    bool InsideOpenQuote(char quote, int caret)
    {
        var doc = _edit!.Document;
        var line = doc.GetLineByOffset(caret);
        bool open = false;
        int i = line.Offset;
        while (i < caret)
        {
            char ch = doc.GetCharAt(i);
            if (ch == '\\' && i + 1 < caret)
            {
                i += 2;
                continue;
            }
            if (ch == quote)
                open = !open;
            i++;
        }
        return open;
    }

    bool ShouldOpenPair(char open, int caret)
    {
        var doc = _edit!.Document;
        bool quote = open is '"' or '\'';
        if (open == '\'' && caret > 0 && IsWordChar(doc.GetCharAt(caret - 1)))
            return false;
        if (quote && caret < doc.TextLength)
        {
            char next = doc.GetCharAt(caret);
            if (IsWordChar(next) || next == open)
                return false;
        }
        return true;
    }

    static bool IsCloser(char c) => c is ')' or ']' or '}' or '"' or '\'';

    static char CloserOf(char c) => c switch
    {
        '(' => ')',
        '[' => ']',
        '{' => '}',
        '"' => '"',
        '\'' => '\'',
        _ => '\0'
    };

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    static Brush TemplateBrush()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x88, 0x1E, 0x3A, 0x36));
        brush.Freeze();
        return brush;
    }

    public static void SelfCheck()
    {
        var spots = Normalize(
        [
            new CaretSpot(5, 5),
            new CaretSpot(1, 3),
            new CaretSpot(2, 4)
        ]);
        if (spots.Count != 2 || spots[0].Start != 1 || spots[0].End != 4 || spots[1].Caret != 5)
            throw new InvalidOperationException("слияние");
        string text = "aa bb aa";
        var hits = CodeCheck.FindHits(text, "aa", true, true, false);
        if (hits.Count != 2)
            throw new InvalidOperationException("вхождения");
    }
}
