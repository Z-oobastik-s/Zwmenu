using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using Zwmenu.Services;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

public sealed partial class CodeEditorWindow
{
    readonly Border _inkPreview = new();
    readonly TextBlock _inkPreviewText = new();
    readonly Border _assist = new();
    readonly TextBlock _assistTitle = new();
    readonly TextBlock _assistBody = new();
    readonly StackPanel _assistActions = new() { Orientation = Orientation.Horizontal };
    readonly McInkPainter _ink = new();
    double _leftWidth = LeftPane;
    double _rightWidth = RightPane;
    bool _dragLeft;
    bool _dragRight;
    double _dragOrigin;
    double _dragStart;
    int _translateAt;
    int _translateLen;
    string _translateWas = "";
    string _translateNow = "";
    CancellationTokenSource? _translateWait;

    UIElement WrapPane(Border pane, bool left)
    {
        var grip = new Border
        {
            Width = 6,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeWE,
            HorizontalAlignment = left ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Tip(grip, left ? "Потяните край, чтобы изменить ширину левой панели" : "Потяните край, чтобы изменить ширину правой панели");
        grip.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                if (left) { _leftWidth = LeftPane; pane.Width = LeftPane; }
                else { _rightWidth = RightPane; pane.Width = RightPane; }
                e.Handled = true;
                return;
            }
            _dragLeft = left;
            _dragRight = !left;
            _dragOrigin = e.GetPosition(this).X;
            _dragStart = pane.ActualWidth > 1 ? pane.ActualWidth : pane.Width;
            pane.BeginAnimation(WidthProperty, null);
            grip.CaptureMouse();
            e.Handled = true;
        };
        grip.MouseMove += (_, e) => DragPane(pane, e);
        grip.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragLeft && !_dragRight)
                return;
            _dragLeft = false;
            _dragRight = false;
            grip.ReleaseMouseCapture();
            e.Handled = true;
        };

        var grid = new Grid();
        if (pane.Child != null)
        {
            var child = pane.Child;
            pane.Child = null;
            grid.Children.Add(child);
        }
        grid.Children.Add(grip);
        pane.Child = grid;
        return pane;
    }

    void DragPane(Border pane, MouseEventArgs e)
    {
        if ((!_dragLeft && !_dragRight) || e.LeftButton != MouseButtonState.Pressed)
            return;
        double dx = e.GetPosition(this).X - _dragOrigin;
        double next = _dragLeft ? _dragStart + dx : _dragStart - dx;
        double max = Math.Max(220, ActualWidth - 46 - 280 - (_dragLeft && _rightOpen ? _right.ActualWidth : 0) - (_dragRight && _leftOpen ? _left.ActualWidth : 0));
        next = Math.Clamp(next, 180, max);
        pane.Width = next;
        if (_dragLeft)
            _leftWidth = next;
        else
            _rightWidth = next;
    }

    Border BuildInkPreview()
    {
        _inkPreview.Visibility = Visibility.Collapsed;
        _inkPreview.Margin = new Thickness(10, 0, 10, 10);
        _inkPreview.Padding = new Thickness(10, 6, 10, 6);
        _inkPreview.Background = TemplateTheme.Brush(Color.FromArgb(0xF2, 0x12, 0x16, 0x1C));
        _inkPreview.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _inkPreview.BorderThickness = new Thickness(1);
        _inkPreview.CornerRadius = new CornerRadius(8);
        _inkPreview.VerticalAlignment = VerticalAlignment.Bottom;
        _inkPreview.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        _inkPreview.IsHitTestVisible = false;
        _inkPreviewText.TextWrapping = TextWrapping.Wrap;
        _inkPreviewText.TextTrimming = TextTrimming.None;
        _inkPreview.MaxHeight = 120;
        _inkPreviewText.FontFamily = CodeFont;
        PaintCodeText(_inkPreviewText);
        _inkPreviewText.FontSize = 14;
        _inkPreview.Child = _inkPreviewText;
        Tip(_inkPreview, "Так текст будет выглядеть в игре");
        return _inkPreview;
    }

    void BuildAssist()
    {
        _assist.Visibility = Visibility.Collapsed;
        _assist.Background = TemplateTheme.Brush(Color.FromArgb(0xCC, 0x08, 0x09, 0x0B));
        var card = new Border
        {
            Width = 520,
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        var stack = new StackPanel();
        _assistTitle.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _assistTitle.FontWeight = FontWeights.SemiBold;
        _assistTitle.FontSize = 15;
        _assistTitle.Margin = new Thickness(0, 0, 0, 8);
        _assistBody.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _assistBody.TextWrapping = TextWrapping.Wrap;
        _assistBody.FontSize = 13.5;
        _assistBody.LineHeight = 20;
        _assistActions.Margin = new Thickness(0, 14, 0, 0);
        stack.Children.Add(_assistTitle);
        stack.Children.Add(_assistBody);
        stack.Children.Add(_assistActions);
        card.Child = stack;
        _assist.Child = card;
        _assist.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _assist)
                HideAssist();
        };
    }

    void BindAssist()
    {
        KeepPaintOrder();
        _edit.ContextMenu = BuildEditMenu();
        _edit.TextArea.ContextMenu = _edit.ContextMenu;
        _plain.ContextMenu = BuildEditMenu();
        _edit.PreviewMouseRightButtonDown += (_, _) =>
        {
            if (_edit.SelectionLength == 0)
            {
                var area = _edit.TextArea;
                var pos = Mouse.GetPosition(area.TextView);
                var hit = area.TextView.GetPosition(pos + area.TextView.ScrollOffset);
                if (hit != null)
                    area.Caret.Position = hit.Value;
            }
        };
    }

    ContextMenu BuildEditMenu()
    {
        var menu = new ContextMenu
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            Padding = new Thickness(4)
        };
        menu.Resources[System.Windows.SystemColors.MenuBrushKey] = TemplateTheme.Brush(TemplateTheme.BgPanel);
        menu.Resources[System.Windows.SystemColors.MenuTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        menu.Resources[System.Windows.SystemColors.HighlightBrushKey] = TemplateTheme.Brush(TemplateTheme.AccentSoft);
        menu.Resources[System.Windows.SystemColors.HighlightTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        menu.Items.Add(MenuRow("Вырезать", () => CutSel()));
        menu.Items.Add(MenuRow("Копировать", () => CopySel()));
        menu.Items.Add(MenuRow("Вставить", () => PasteSel()));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuRow("Перевести", () => _ = TranslateSelection()));
        menu.Items.Add(MenuRow("Объяснить параметр", ExplainParameter));
        return menu;
    }

    static MenuItem MenuRow(string title, Action run)
    {
        var item = new MenuItem
        {
            Header = title,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel)
        };
        item.Click += (_, _) => run();
        return item;
    }

    void CutSel()
    {
        if (_plain.Visibility == Visibility.Visible) _plain.Cut();
        else _edit.Cut();
    }

    void CopySel()
    {
        if (_plain.Visibility == Visibility.Visible) _plain.Copy();
        else _edit.Copy();
    }

    void PasteSel()
    {
        if (_plain.Visibility == Visibility.Visible) _plain.Paste();
        else _edit.Paste();
    }

    void RedoEdit()
    {
        if (_doc == null || _doc.Schematic)
            return;
        if (_plain.Visibility == Visibility.Visible)
        {
            if (_plain.CanRedo)
                _plain.Redo();
            return;
        }
        if (_edit.CanRedo)
            _edit.Redo();
    }

    void UndoEdit()
    {
        if (_doc == null || _doc.Schematic)
            return;
        if (_plain.Visibility == Visibility.Visible)
        {
            if (_plain.CanUndo)
                _plain.Undo();
            return;
        }
        if (_edit.CanUndo)
            _edit.Undo();
    }

    void KeepPaintOrder()
    {
        var list = _edit.TextArea.TextView.LineTransformers;
        list.Remove(_rolePaint);
        list.Remove(_yamlPaint);
        list.Add(_rolePaint);
        list.Add(_yamlPaint);
        KeepInkLast();
    }

    void KeepInkLast()
    {
        var list = _edit.TextArea.TextView.LineTransformers;
        if (list.Contains(_ink) && list.IndexOf(_ink) == list.Count - 1)
            return;
        list.Remove(_ink);
        list.Add(_ink);
    }

    void RefreshInk()
    {
        _inkPreview.Visibility = Visibility.Collapsed;
        if (_doc == null || _doc.Schematic || _doc.PlainOnly || _edit.Document == null)
            return;
        KeepPaintOrder();
        bool game = CodeLookStore.For(_doc.Lang).GameInk;
        _ink.SetEnabled(game);
        _ink.Rebuild(_edit.Document);
    }

    async Task TranslateSelection()
    {
        if (_doc == null || _doc.Schematic)
            return;
        string text;
        int at;
        int len;
        if (_plain.Visibility == Visibility.Visible)
        {
            text = _plain.SelectedText;
            at = _plain.SelectionStart;
            len = _plain.SelectionLength;
            if (len == 0)
            {
                text = _plain.Text;
                at = 0;
                len = text.Length;
            }
        }
        else
        {
            text = _edit.SelectedText;
            at = _edit.SelectionStart;
            len = _edit.SelectionLength;
            if (len == 0)
            {
                var line = _edit.Document.GetLineByNumber(_edit.TextArea.Caret.Line);
                at = line.Offset;
                len = line.Length;
                text = _edit.Document.GetText(line);
            }
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            ShowToast("Сначала выделите текст.");
            return;
        }

        _translateAt = at;
        _translateLen = len;
        _translateWas = CurrentSlice(at, len);
        _translateNow = "";
        ShowAssist("Перевод", "Перевожу…", apply: false);

        _translateWait?.Cancel();
        _translateWait = new CancellationTokenSource();
        try
        {
            string done = await ScreenText.TranslateEditorAsync(text, _translateWait.Token);
            if (string.IsNullOrWhiteSpace(done))
            {
                ShowAssist("Перевод", "Перевод не получился. Проверьте сеть и попробуйте снова.", apply: false);
                return;
            }
            _translateNow = done;
            string dir = ScreenText.IsMostlyCyrillic(text) ? "На английский" : "На русский";
            ShowAssist("Перевод", dir + ":\n" + done, apply: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            ShowAssist("Перевод", "Перевод не получился. Проверьте сеть и попробуйте снова.", apply: false);
        }
    }

    void ExplainParameter()
    {
        if (_doc == null)
            return;
        string text = _plain.Visibility == Visibility.Visible ? _plain.Text : _edit.Text;
        int line = _plain.Visibility == Visibility.Visible
            ? _plain.GetLineIndexFromCharacterIndex(_plain.CaretIndex) + 1
            : _edit.TextArea.Caret.Line;
        string selected = _plain.Visibility == Visibility.Visible ? _plain.SelectedText : _edit.SelectedText;
        string say = CodeExplain.Explain(_doc.Path, text, line, selected);
        ShowAssist("Параметр", say, apply: false);
    }

    void ShowAssist(string title, string body, bool apply)
    {
        _assistTitle.Text = title;
        _assistBody.Text = body;
        _assistActions.Children.Clear();
        if (apply)
        {
            var use = TemplateTheme.Pill("Применить перевод", ApplyTranslation, accent: true, hint: "Заменить выделенный текст переводом");
            use.Margin = new Thickness(0, 0, 8, 0);
            _assistActions.Children.Add(use);
        }
        var close = TemplateTheme.Pill("Закрыть", HideAssist, hint: "Закрыть это окно");
        _assistActions.Children.Add(close);
        _assist.Visibility = Visibility.Visible;
    }

    void HideAssist()
    {
        _translateWait?.Cancel();
        _assist.Visibility = Visibility.Collapsed;
    }

    void ApplyTranslation()
    {
        if (string.IsNullOrEmpty(_translateNow))
            return;
        string now = CurrentSlice(_translateAt, _translateLen);
        if (!string.Equals(now, _translateWas, StringComparison.Ordinal))
        {
            ShowToast("Текст уже изменился. Выделите его снова и переведите ещё раз.");
            return;
        }
        if (_plain.Visibility == Visibility.Visible)
        {
            _plain.Select(_translateAt, _translateLen);
            _plain.SelectedText = _translateNow;
        }
        else
        {
            _edit.Document.Replace(_translateAt, _translateLen, _translateNow);
            _edit.Select(_translateAt, _translateNow.Length);
        }
        HideAssist();
        ShowToast("Перевод поставлен на место выделенного текста.");
    }

    static Color ShowInk(byte r, byte g, byte b) =>
        r + g + b < 36 ? Color.FromRgb(0x5A, 0x5A, 0x5A) : Color.FromRgb(r, g, b);

    void OnEditClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || _edit.Document == null)
            return;
        if (e.ClickCount >= 4)
        {
            _edit.SelectAll();
            e.Handled = true;
            return;
        }

        int offset = EditOffsetAt(e);
        if (e.ClickCount == 3)
        {
            var line = _edit.Document.GetLineByOffset(Math.Clamp(offset, 0, _edit.Document.TextLength));
            _edit.Select(line.Offset, line.Length);
            e.Handled = true;
            return;
        }

        SelectToken(_edit.Document.Text, offset, (start, len) => _edit.Select(start, len));
        e.Handled = true;
    }

    void OnPlainClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2)
            return;
        if (e.ClickCount >= 4)
        {
            _plain.SelectAll();
            e.Handled = true;
            return;
        }

        int offset = _plain.GetCharacterIndexFromPoint(e.GetPosition(_plain), true);
        if (offset < 0)
            offset = _plain.CaretIndex;
        if (e.ClickCount == 3)
        {
            int line = _plain.GetLineIndexFromCharacterIndex(offset);
            if (line < 0)
                return;
            int start = _plain.GetCharacterIndexFromLineIndex(line);
            int len = _plain.GetLineLength(line);
            _plain.Select(start, len);
            e.Handled = true;
            return;
        }

        SelectToken(_plain.Text, offset, (start, len) => _plain.Select(start, len));
        e.Handled = true;
    }

    int EditOffsetAt(MouseButtonEventArgs e)
    {
        var view = _edit.TextArea.TextView;
        var pos = e.GetPosition(view);
        var hit = view.GetPosition(pos + view.ScrollOffset);
        if (hit == null || _edit.Document == null)
            return _edit.CaretOffset;
        return _edit.Document.GetOffset(hit.Value.Line, hit.Value.Column);
    }

    static void SelectToken(string text, int offset, Action<int, int> select)
    {
        if (string.IsNullOrEmpty(text))
            return;
        int at = Math.Clamp(offset, 0, text.Length - 1);
        if (char.IsWhiteSpace(text[at]) && at > 0 && !char.IsWhiteSpace(text[at - 1]))
            at--;
        if (char.IsWhiteSpace(text[at]))
            return;
        int start = at;
        int end = at + 1;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
            start--;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
            end++;
        select(start, end - start);
    }

    ContextMenu TabMenu(Doc doc)
    {
        var menu = new ContextMenu
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            Padding = new Thickness(4)
        };
        menu.Resources[System.Windows.SystemColors.MenuBrushKey] = TemplateTheme.Brush(TemplateTheme.BgPanel);
        menu.Resources[System.Windows.SystemColors.MenuTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        menu.Resources[System.Windows.SystemColors.HighlightBrushKey] = TemplateTheme.Brush(TemplateTheme.AccentSoft);
        menu.Resources[System.Windows.SystemColors.HighlightTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        var item = MenuRow("Скопировать путь", () => CopyTabPath(doc));
        if (string.IsNullOrWhiteSpace(doc.Path))
            item.IsEnabled = false;
        menu.Items.Add(item);
        return menu;
    }

    void CopyTabPath(Doc doc)
    {
        if (string.IsNullOrWhiteSpace(doc.Path))
        {
            _status.Text = "У этого файла ещё нет пути.";
            return;
        }
        System.Windows.Clipboard.SetText(doc.Path);
        ShowToast("Путь скопирован.");
    }

    string CurrentSlice(int at, int len)
    {
        string text = _plain.Visibility == Visibility.Visible ? _plain.Text : _edit.Text;
        if (at < 0 || len < 0 || at + len > text.Length)
            return "";
        return text.Substring(at, len);
    }

    sealed class McInkPainter : DocumentColorizingTransformer
    {
        IReadOnlyList<McInkRun> _runs = [];
        int _stamp = -1;
        string _text = "";
        bool _on = true;
        readonly Dictionary<int, Brush> _brushes = [];

        public void Rebuild(TextDocument doc)
        {
            string text = doc.Text;
            int stamp = doc.Version?.GetHashCode() ?? text.GetHashCode();
            if (stamp == _stamp && text == _text)
                return;
            _stamp = stamp;
            _text = text;
            _runs = _on && McInk.LooksPainted(text) ? McInk.Paint(text) : [];
        }

        public void SetEnabled(bool on)
        {
            if (_on == on)
                return;
            _on = on;
            if (!on)
                _runs = [];
            else
                _stamp = -1;
        }

        protected override void ColorizeLine(DocumentLine line)
        {
            if (!_on || _runs.Count == 0)
                return;
            int lineStart = line.Offset;
            int lineEnd = line.EndOffset;
            int i = FirstRun(lineStart);
            for (; i < _runs.Count; i++)
            {
                var run = _runs[i];
                if (run.At >= lineEnd)
                    break;
                int start = Math.Max(run.At, lineStart);
                int end = Math.Min(run.At + run.Len, lineEnd);
                if (end <= start)
                    continue;
                var brush = InkBrush(run.R, run.G, run.B);
                ChangeLinePart(start, end, element => element.TextRunProperties.SetForegroundBrush(brush));
            }
        }

        Brush InkBrush(byte r, byte g, byte b)
        {
            int key = (r << 16) | (g << 8) | b;
            if (_brushes.TryGetValue(key, out var hit))
                return hit;
            var brush = TemplateTheme.Brush(ShowInk(r, g, b));
            _brushes[key] = brush;
            return brush;
        }

        int FirstRun(int lineStart)
        {
            int lo = 0, hi = _runs.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_runs[mid].At + _runs[mid].Len <= lineStart)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            return lo;
        }
    }
}
