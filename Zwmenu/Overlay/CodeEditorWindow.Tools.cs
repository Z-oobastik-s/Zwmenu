using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Zwmenu.Services;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

public sealed partial class CodeEditorWindow
{
    readonly Border _topBar = new();
    readonly Border _left = new();
    readonly Border _right = new();
    readonly Border _activity = new();
    readonly Border _palette = new();
    readonly Border _help = new();
    readonly ListBox _files = TemplateTheme.DarkList();
    readonly ListBox _outline = TemplateTheme.DarkList();
    readonly ListBox _bookmarks = TemplateTheme.DarkList();
    readonly ListBox _hitsList = TemplateTheme.DarkList();
    readonly ListBox _folderHits = TemplateTheme.DarkList();
    readonly ListBox _paletteList = TemplateTheme.DarkList();
    readonly TextBox _paletteFind = TemplateTheme.Field();
    readonly TextBox _folderFind = TemplateTheme.Field();
    readonly TextBlock _leftTitle = new();
    readonly TextBlock _rightTitle = new();
    readonly StackPanel _leftBody = new();
    readonly StackPanel _rightBody = new();
    readonly HashSet<int> _marksOn = new();
    readonly List<(string Title, string Keys, Action Run)> _commands = new();
    const double RightPane = 340;
    string _leftMode = "files";
    string _rightMode = "problems";
    readonly List<string> _closed = new();

    UIElement BuildShell()
    {
        Width = 1280;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        BuildCommands();

        _topBar.Child = BuildTop();
        _topBar.Padding = new Thickness(8, 8, 8, 0);

        _activity.Width = 58;
        _activity.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _activity.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _activity.BorderThickness = new Thickness(0, 0, 1, 0);
        _activity.Child = BuildActivity();

        _left.Width = 230;
        _left.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _left.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _left.BorderThickness = new Thickness(0, 0, 1, 0);
        _left.Child = BuildLeft();

        _right.Width = RightPane;
        _right.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _right.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _right.BorderThickness = new Thickness(1, 0, 0, 0);
        _right.Child = BuildRight();

        var tabsScroll = new ScrollViewer
        {
            Content = _tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 6, 0, 6)
        };
        CompareWindow.HideBars(tabsScroll);

        var body = new Grid();
        body.Children.Add(_edit);
        body.Children.Add(_plain);

        var center = new DockPanel { Margin = new Thickness(8, 0, 8, 0) };
        DockPanel.SetDock(_findBar, Dock.Top);
        DockPanel.SetDock(_manyBar, Dock.Top);
        DockPanel.SetDock(_gotoBar, Dock.Top);
        DockPanel.SetDock(tabsScroll, Dock.Top);
        center.Children.Add(_findBar);
        center.Children.Add(_manyBar);
        center.Children.Add(_gotoBar);
        center.Children.Add(tabsScroll);
        center.Children.Add(body);

        var work = new DockPanel();
        DockPanel.SetDock(_activity, Dock.Left);
        DockPanel.SetDock(_left, Dock.Left);
        DockPanel.SetDock(_right, Dock.Right);
        work.Children.Add(_activity);
        work.Children.Add(_left);
        work.Children.Add(_right);
        work.Children.Add(center);

        var bottom = BuildBottom();
        var root = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(_topBar, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(_topBar);
        root.Children.Add(bottom);
        root.Children.Add(work);

        BuildPalette();
        BuildHelp();
        var host = new Grid();
        host.Children.Add(root);
        host.Children.Add(_palette);
        host.Children.Add(_help);
        ShowLeft("files");
        ShowRight("problems");
        return host;
    }

    WrapPanel BuildTop()
    {
        var row = new WrapPanel();
        row.Children.Add(TemplateTheme.Pill("Открыть", OpenDialog, hint: "Ctrl O"));
        row.Children.Add(TemplateTheme.Pill("Сохранить", () => Save(false), accent: true, hint: "Ctrl S"));
        row.Children.Add(TemplateTheme.Pill("Найти", () => ShowFind(false), hint: "Ctrl F"));
        row.Children.Add(TemplateTheme.Pill("Заменить", () => ShowFind(true), hint: "Ctrl H"));
        row.Children.Add(TemplateTheme.Pill("Команды", ShowPalette, hint: "Ctrl Shift P"));
        row.Children.Add(TemplateTheme.Pill("Формат", FormatDoc));
        row.Children.Add(TemplateTheme.Pill("Проверить", RunCheck));
        row.Children.Add(TemplateTheme.Pill("Панели", ToggleBars, hint: "Спрятать или вернуть верхнюю ленту"));
        row.Children.Add(TemplateTheme.Pill("Дзен", ToggleZen, hint: "F11"));
        return row;
    }

    StackPanel BuildActivity()
    {
        var col = new StackPanel { Margin = new Thickness(4, 8, 4, 8) };
        col.Children.Add(Act("Файлы", () => ToggleLeftMode("files")));
        col.Children.Add(Act("Узлы", () => ToggleLeftMode("outline")));
        col.Children.Add(Act("Папка", () => ToggleLeftMode("folder")));
        col.Children.Add(Act("Ошибки", () => ToggleRightMode("problems")));
        col.Children.Add(Act("Поиск", () => ToggleRightMode("hits")));
        col.Children.Add(Act("Метки", () => ToggleRightMode("marks")));
        col.Children.Add(Act("Ещё", ShowPalette));
        return col;
    }

    Border Act(string text, Action click)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        };
        var box = new Border
        {
            Child = label,
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(2, 6, 2, 6),
            CornerRadius = new CornerRadius(6),
            Background = TemplateTheme.Brush(TemplateTheme.BtnBg),
            Cursor = Cursors.Hand
        };
        box.MouseLeftButtonUp += (_, _) => click();
        return box;
    }

    DockPanel BuildLeft()
    {
        var dock = new DockPanel { Margin = new Thickness(8) };
        _leftTitle.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _leftTitle.FontWeight = FontWeights.SemiBold;
        _leftTitle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_leftTitle, Dock.Top);
        _folderFind.Margin = new Thickness(0, 0, 0, 6);
        _folderFind.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_folderFind, Dock.Top);
        _folderFind.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                SearchFolder();
                e.Handled = true;
            }
        };
        _files.MouseLeftButtonUp += (_, _) => OpenListed(_files);
        _outline.MouseLeftButtonUp += (_, _) => JumpOutline();
        _folderHits.MouseLeftButtonUp += (_, _) => OpenFolderHit();
        CompareWindow.HideBars(_files);
        CompareWindow.HideBars(_outline);
        CompareWindow.HideBars(_folderHits);
        dock.Children.Add(_leftTitle);
        dock.Children.Add(_folderFind);
        dock.Children.Add(_leftBody);
        return dock;
    }

    DockPanel BuildRight()
    {
        var dock = new DockPanel { Margin = new Thickness(8) };
        _rightTitle.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _rightTitle.FontWeight = FontWeights.SemiBold;
        _rightTitle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_rightTitle, Dock.Top);
        _hitsList.MouseLeftButtonUp += (_, _) => JumpHit();
        _bookmarks.MouseLeftButtonUp += (_, _) => JumpMarkItem();
        CompareWindow.HideBars(_hitsList);
        CompareWindow.HideBars(_bookmarks);
        dock.Children.Add(_rightTitle);
        dock.Children.Add(_rightBody);
        return dock;
    }

    void ToggleLeftMode(string mode)
    {
        if (_leftOpen && _leftMode == mode)
            ToggleLeft();
        else
        {
            _leftOpen = true;
            Slide(_left, 230);
            ShowLeft(mode);
        }
    }

    void ToggleRightMode(string mode)
    {
        if (_rightOpen && _rightMode == mode)
            ToggleRight();
        else
        {
            _rightOpen = true;
            Slide(_right, RightPane);
            ShowRight(mode);
        }
    }

    void ToggleLeft()
    {
        _leftOpen = !_leftOpen;
        Slide(_left, _leftOpen ? 230 : 0);
    }

    void ToggleRight()
    {
        _rightOpen = !_rightOpen;
        Slide(_right, _rightOpen ? RightPane : 0);
    }

    void ToggleBars()
    {
        _barOpen = !_barOpen;
        _topBar.Visibility = _barOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    void ToggleZen()
    {
        _zen = !_zen;
        _activity.Visibility = _zen ? Visibility.Collapsed : Visibility.Visible;
        _left.Visibility = _zen ? Visibility.Collapsed : Visibility.Visible;
        _right.Visibility = _zen ? Visibility.Collapsed : Visibility.Visible;
        _topBar.Visibility = _zen || !_barOpen ? Visibility.Collapsed : Visibility.Visible;
        _status.Text = _zen ? "Дзен. Escape или F11 возвращает панели." : _status.Text;
        if (!_zen)
            RefreshStatus();
    }

    static void WrapProblems(ListBox list)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.MarginProperty, new Thickness(2, 3, 2, 3));
        list.ItemTemplate = new DataTemplate { VisualTree = text };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
    }

    static void Slide(Border panel, double width)
    {
        panel.Visibility = Visibility.Visible;
        var anim = new DoubleAnimation(width, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            panel.BeginAnimation(WidthProperty, null);
            panel.Width = width;
            if (width <= 0)
                panel.Visibility = Visibility.Collapsed;
        };
        panel.BeginAnimation(WidthProperty, anim);
    }

    void ShowLeft(string mode)
    {
        _leftMode = mode;
        _leftBody.Children.Clear();
        _folderFind.Visibility = mode == "folder" ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "files")
        {
            _leftTitle.Text = "Файлы";
            FillFiles();
            _leftBody.Children.Add(_files);
        }
        else if (mode == "outline")
        {
            _leftTitle.Text = "Структура";
            RefreshOutline();
            _leftBody.Children.Add(_outline);
        }
        else
        {
            _leftTitle.Text = "Поиск в папке";
            _leftBody.Children.Add(_folderHits);
        }
    }

    void ShowRight(string mode)
    {
        _rightMode = mode;
        _rightBody.Children.Clear();
        if (mode == "problems")
        {
            _rightTitle.Text = "Проверка";
            _rightBody.Children.Add(_problems);
        }
        else if (mode == "hits")
        {
            _rightTitle.Text = "Совпадения";
            _rightBody.Children.Add(_hitsList);
        }
        else
        {
            _rightTitle.Text = "Закладки";
            FillMarks();
            _rightBody.Children.Add(_bookmarks);
        }
    }

    void RefreshSide()
    {
        FillFiles();
        RefreshOutline();
        FillMarks();
        if (_problems.Items.Count == 0 && _rightMode == "problems")
            _problems.Items.Add("Ошибок нет");
    }

    void FillFiles()
    {
        _files.Items.Clear();
        foreach (var doc in _docs)
        {
            string name = string.IsNullOrWhiteSpace(doc.Path) ? "Новый файл" : Path.GetFileName(doc.Path);
            if (doc.Dirty)
                name += " *";
            _files.Items.Add(name);
        }
        foreach (string path in _recent.Where(File.Exists).Take(12))
        {
            if (_docs.Any(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            _files.Items.Add(Path.GetFileName(path));
        }
        _files.Tag = _docs.Select(d => d.Path).Concat(_recent.Where(File.Exists)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    void OpenListed(ListBox list)
    {
        if (list.SelectedIndex < 0)
            return;
        if (list.SelectedIndex < _docs.Count)
        {
            ShowDoc(_docs[list.SelectedIndex]);
            return;
        }
        string? name = list.SelectedItem as string;
        string? path = _recent.FirstOrDefault(p => Path.GetFileName(p) == name);
        if (path != null)
            OpenPath(path);
    }

    void RefreshOutline()
    {
        if (_leftMode != "outline" || _doc == null || _doc.Schematic || _doc.PlainOnly)
            return;
        var items = CodeOutline.Build(_edit.Text, _doc.Lang);
        _outline.Items.Clear();
        foreach (var item in items)
            _outline.Items.Add(new string(' ', item.Depth * 2) + item.Title + "   " + item.Line);
        _outline.Tag = items;
    }

    void JumpOutline()
    {
        if (_outline.SelectedIndex < 0 || _outline.Tag is not IReadOnlyList<OutlineItem> items)
            return;
        if (_outline.SelectedIndex >= items.Count)
            return;
        JumpLine(items[_outline.SelectedIndex].Line);
    }

    void JumpLine(int line)
    {
        if (_edit.Document == null)
            return;
        line = Math.Clamp(line, 1, _edit.Document.LineCount);
        _edit.CaretOffset = _edit.Document.GetLineByNumber(line).Offset;
        _edit.ScrollTo(line, 0);
        _edit.Focus();
    }

    void SearchFolder()
    {
        string? dir = _doc != null && !string.IsNullOrWhiteSpace(_doc.Path) ? Path.GetDirectoryName(_doc.Path) : null;
        if (string.IsNullOrWhiteSpace(dir))
        {
            _status.Text = "Сначала откройте файл из папки.";
            return;
        }
        var hits = CodeEditOps.FindInFolder(dir, _folderFind.Text, _matchCase.IsChecked == true);
        _folderHits.Items.Clear();
        foreach (var hit in hits)
            _folderHits.Items.Add(Path.GetFileName(hit.Path) + ":" + hit.Line + "  " + hit.Text);
        _folderHits.Tag = hits;
        _status.Text = "В папке найдено: " + hits.Count;
    }

    void OpenFolderHit()
    {
        if (_folderHits.SelectedIndex < 0 || _folderHits.Tag is not List<(string Path, int Line, string Text)> hits)
            return;
        if (_folderHits.SelectedIndex >= hits.Count)
            return;
        var hit = hits[_folderHits.SelectedIndex];
        OpenPath(hit.Path);
        JumpLine(hit.Line);
    }

    void ShowAllHits()
    {
        try
        {
            var hits = Hits();
            _hitsList.Items.Clear();
            foreach (var hit in hits.Take(400))
            {
                var line = _edit.Document.GetLineByOffset(hit.At);
                _hitsList.Items.Add("Строка " + line.LineNumber + ": " + _edit.Document.GetText(line).Trim());
            }
            _hitsList.Tag = hits;
            _rightOpen = true;
            Slide(_right, RightPane);
            ShowRight("hits");
        }
        catch (Exception ex)
        {
            _status.Text = "Выражение: " + CodeSay.From(ex);
        }
    }

    void JumpHit()
    {
        if (_hitsList.SelectedIndex < 0 || _hitsList.Tag is not List<CodeHit> hits)
            return;
        if (_hitsList.SelectedIndex >= hits.Count)
            return;
        var hit = hits[_hitsList.SelectedIndex];
        _edit.Select(hit.At, hit.Len);
        _edit.ScrollTo(_edit.Document.GetLineByOffset(hit.At).LineNumber, 0);
        _edit.Focus();
    }

    void ToggleBookmark()
    {
        if (_doc == null || _doc.Schematic)
            return;
        int line = _edit.TextArea.Caret.Line;
        if (!_marksOn.Add(line))
            _marksOn.Remove(line);
        FillMarks();
        _status.Text = _marksOn.Contains(line) ? "Закладка на строке " + line : "Закладка снята";
    }

    void JumpBookmark(int dir)
    {
        if (_marksOn.Count == 0)
            return;
        int line = _edit.TextArea.Caret.Line;
        var ordered = _marksOn.OrderBy(n => n).ToList();
        int pick = dir > 0
            ? ordered.FirstOrDefault(n => n > line, ordered[0])
            : ordered.LastOrDefault(n => n < line, ordered[^1]);
        JumpLine(pick);
    }

    void FillMarks()
    {
        _bookmarks.Items.Clear();
        foreach (int line in _marksOn.OrderBy(n => n))
        {
            string text = "";
            if (_edit.Document != null && line >= 1 && line <= _edit.Document.LineCount)
                text = _edit.Document.GetText(_edit.Document.GetLineByNumber(line)).Trim();
            _bookmarks.Items.Add(line + "  " + text);
        }
    }

    void JumpMarkItem()
    {
        if (_bookmarks.SelectedIndex < 0)
            return;
        var ordered = _marksOn.OrderBy(n => n).ToList();
        if (_bookmarks.SelectedIndex < ordered.Count)
            JumpLine(ordered[_bookmarks.SelectedIndex]);
    }

    void BuildCommands()
    {
        _commands.Clear();
        void Add(string title, string keys, Action run) => _commands.Add((title, keys, run));
        Add("Открыть", "Ctrl O", OpenDialog);
        Add("Новый файл", "Ctrl N", NewDoc);
        Add("Сохранить", "Ctrl S", () => Save(false));
        Add("Сохранить как", "Ctrl Shift S", () => Save(true));
        Add("Сохранить все", "Ctrl Alt S", SaveAll);
        Add("Перечитать с диска", "F5", ReloadNow);
        Add("Сохранять в UTF 8", "", () => SetEncoding("UTF 8"));
        Add("Сохранять в Windows 1251", "", () => SetEncoding("Windows 1251"));
        Add("Переводы строк LF", "", () => SetNewLine("\n"));
        Add("Переводы строк CRLF", "", () => SetNewLine("\r\n"));
        Add("К строке", "Ctrl G", ShowGoto);
        Add("Найти", "Ctrl F", () => ShowFind(false));
        Add("Заменить", "Ctrl H", () => ShowFind(true));
        Add("Несколько замен", "Ctrl Shift F", ToggleMany);
        Add("Формат документа", "", FormatDoc);
        Add("Проверить", "", RunCheck);
        Add("Следующая ошибка", "F8", () => JumpIssue(1));
        Add("Предыдущая ошибка", "Shift F8", () => JumpIssue(-1));
        Add("Перенос строк", "", ToggleWrap);
        Add("Следующее вхождение", "Ctrl D", () => _multi.AddNextOccurrence());
        Add("Все вхождения слова", "Ctrl Shift L", () => _multi.SelectAllOccurrences());
        Add("Курсор строкой выше", "Ctrl Alt Up", () => _multi.AddVertical(-1));
        Add("Курсор строкой ниже", "Ctrl Alt Down", () => _multi.AddVertical(1));
        Add("Дублировать строку", "Ctrl Shift D", DuplicateLine);
        Add("Строку вверх", "Alt Up", () => MoveLine(-1));
        Add("Строку вниз", "Alt Down", () => MoveLine(1));
        Add("Комментарий строки", "Ctrl /", ToggleComment);
        Add("Сортировать строки А Я", "", () => Transform(t => CodeEditOps.SortLines(t, false)));
        Add("Сортировать строки Я А", "", () => Transform(t => CodeEditOps.SortLines(t, true)));
        Add("Уникальные строки", "", () => Transform(CodeEditOps.UniqueLines));
        Add("Перевернуть строки", "", () => Transform(CodeEditOps.ReverseLines));
        Add("Убрать пустые строки", "", () => Transform(CodeEditOps.DropEmpty));
        Add("Обрезать пробелы справа", "", () => Transform(CodeEditOps.TrimRight));
        Add("Склеить строки", "", () => Transform(CodeEditOps.JoinLines));
        Add("Верхний регистр", "", () => TransformSel(CodeEditOps.Upper));
        Add("Нижний регистр", "", () => TransformSel(CodeEditOps.Lower));
        Add("Как заголовок", "", () => TransformSel(CodeEditOps.Title));
        Add("Табы в пробелы", "", () => Transform(t => CodeEditOps.TabsToSpaces(t, _edit.Options.IndentationSize)));
        Add("Пробелы в табы", "", () => Transform(t => CodeEditOps.SpacesToTabs(t, _edit.Options.IndentationSize)));
        Add("Сжать JSON", "", MinifyJson);
        Add("Кодировать Base64", "", () => TransformSel(CodeEditOps.ToBase64));
        Add("Раскодировать Base64", "", () => TransformSel(Safe64));
        Add("Кодировать адрес", "", () => TransformSel(CodeEditOps.UrlEncode));
        Add("Раскодировать адрес", "", () => TransformSel(CodeEditOps.UrlDecode));
        Add("Кодировать HTML", "", () => TransformSel(CodeEditOps.HtmlEncode));
        Add("Раскодировать HTML", "", () => TransformSel(CodeEditOps.HtmlDecode));
        Add("Показать пробелы", "", ToggleSpaces);
        Add("Закладка", "Ctrl F2", ToggleBookmark);
        Add("К парной скобке", "Ctrl ]", JumpBracket);
        Add("Статистика", "", ShowStats);
        Add("Копировать путь", "", CopyPath);
        Add("Открыть папку файла", "", Reveal);
        Add("Закрыть другие вкладки", "", CloseOthers);
        Add("Вернуть закрытую вкладку", "", ReopenClosed);
        Add("Поиск в папке", "", () => ToggleLeftMode("folder"));
        Add("Структура файла", "", () => ToggleLeftMode("outline"));
        Add("Справка по клавишам", "F1", ShowHelp);
        Add("Режим дзен", "F11", ToggleZen);
    }

    void BuildPalette()
    {
        _palette.Visibility = Visibility.Collapsed;
        _palette.Background = TemplateTheme.Brush(Color.FromArgb(0xCC, 0x08, 0x09, 0x0B));
        var card = new Border
        {
            Width = 520,
            MaxHeight = 420,
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 70, 0, 0)
        };
        var stack = new StackPanel();
        stack.Children.Add(_paletteFind);
        _paletteFind.Margin = new Thickness(0, 0, 0, 8);
        _paletteFind.TextChanged += (_, _) => FillPalette();
        _paletteFind.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { RunPalette(); e.Handled = true; }
            if (e.Key == Key.Down) { MovePalette(1); e.Handled = true; }
            if (e.Key == Key.Up) { MovePalette(-1); e.Handled = true; }
            if (e.Key == Key.Escape) { _palette.Visibility = Visibility.Collapsed; e.Handled = true; }
        };
        _paletteList.MaxHeight = 320;
        _paletteList.MouseLeftButtonUp += (_, _) => RunPalette();
        CompareWindow.HideBars(_paletteList);
        stack.Children.Add(_paletteList);
        card.Child = stack;
        _palette.Child = card;
        _palette.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _palette)
                _palette.Visibility = Visibility.Collapsed;
        };
    }

    void ShowPalette()
    {
        _palette.Visibility = Visibility.Visible;
        _paletteFind.Text = "";
        FillPalette();
        _paletteFind.Focus();
    }

    void FillPalette()
    {
        string q = _paletteFind.Text.Trim();
        _paletteList.Items.Clear();
        foreach (var cmd in _commands)
        {
            if (q.Length > 0 && cmd.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            _paletteList.Items.Add(cmd.Keys.Length == 0 ? cmd.Title : cmd.Title + "    " + cmd.Keys);
        }
        if (_paletteList.Items.Count > 0)
            _paletteList.SelectedIndex = 0;
    }

    void MovePalette(int dir)
    {
        if (_paletteList.Items.Count == 0)
            return;
        _paletteList.SelectedIndex = Math.Clamp(_paletteList.SelectedIndex + dir, 0, _paletteList.Items.Count - 1);
        _paletteList.ScrollIntoView(_paletteList.SelectedItem);
    }

    void RunPalette()
    {
        if (_paletteList.SelectedItem is not string label)
            return;
        var cmd = _commands.FirstOrDefault(c => label.StartsWith(c.Title, StringComparison.Ordinal));
        _palette.Visibility = Visibility.Collapsed;
        cmd.Run?.Invoke();
        RefreshStatus();
        _edit.Focus();
    }

    void BuildHelp()
    {
        _help.Visibility = Visibility.Collapsed;
        _help.Background = TemplateTheme.Brush(Color.FromArgb(0xCC, 0x08, 0x09, 0x0B));
        var text = new TextBlock
        {
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 20,
            Text = string.Join("\n", new[]
            {
                "Ctrl и щелчок: ещё один курсор.",
                "Ctrl и протяжка: ещё одно выделение. Delete или Backspace стирает только выделенное.",
                "Печать идёт сразу во всех курсорах.",
                "Ctrl D: следующее такое же слово. Ctrl Shift L: все такие слова.",
                "Ctrl Alt вверх или вниз: курсор на соседней строке.",
                "Alt и протяжка: прямоугольное выделение столбца.",
                "Ctrl B и Ctrl J: левая и правая панели.",
                "Ctrl Shift P: все команды. F8: следующая ошибка. F5: перечитать файл. F11: дзен. Escape снимает лишние курсоры."
            })
        };
        _help.Child = new Border
        {
            Width = 560,
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = text
        };
        _help.MouseLeftButtonDown += (_, _) => _help.Visibility = Visibility.Collapsed;
    }

    void ShowHelp() => _help.Visibility = Visibility.Visible;

    bool CanEditText() => _doc != null && !_doc.Schematic && !_doc.PlainOnly;

    void Transform(Func<string, string> op)
    {
        if (!CanEditText())
            return;
        try { _edit.Document.Text = op(_edit.Text); }
        catch (Exception ex) { _status.Text = CodeSay.From(ex); }
    }

    void TransformSel(Func<string, string> op)
    {
        if (!CanEditText())
            return;
        try
        {
            if (_edit.SelectionLength > 0)
                _edit.SelectedText = op(_edit.SelectedText);
            else
                _edit.Document.Text = op(_edit.Text);
        }
        catch (Exception ex) { _status.Text = CodeSay.From(ex); }
    }

    string Safe64(string text)
    {
        try { return CodeEditOps.FromBase64(text); }
        catch { _status.Text = "Это не Base64."; return text; }
    }

    void MinifyJson()
    {
        if (!CanEditText() || _doc?.Lang != "json")
        {
            _status.Text = "Сжатие есть для JSON.";
            return;
        }
        Transform(CodeEditOps.MinifyJson);
    }

    void MoveLine(int dir)
    {
        if (!CanEditText())
            return;
        int lineNo = _edit.TextArea.Caret.Line;
        int other = lineNo + dir;
        if (other < 1 || other > _edit.Document.LineCount)
            return;
        var a = _edit.Document.GetLineByNumber(Math.Min(lineNo, other));
        var b = _edit.Document.GetLineByNumber(Math.Max(lineNo, other));
        string top = _edit.Document.GetText(a);
        string bot = _edit.Document.GetText(b);
        _edit.Document.Replace(a.Offset, b.EndOffset - a.Offset, bot + "\n" + top);
        JumpLine(other);
    }

    void JumpBracket()
    {
        if (!CanEditText())
            return;
        _braces.Update(_edit);
        int caret = _edit.CaretOffset;
        int at = caret > 0 ? caret - 1 : 0;
        if (caret < _edit.Document.TextLength && IsBraceChar(_edit.Document.GetCharAt(caret)))
            at = caret;
        else if (caret == 0 || !IsBraceChar(_edit.Document.GetCharAt(at)))
            return;
        int other = MatchBrace(_edit.Document, at);
        if (other >= 0)
        {
            _edit.CaretOffset = other;
            _edit.ScrollTo(_edit.Document.GetLineByOffset(other).LineNumber, 0);
        }
    }

    static bool IsBraceChar(char c) => c is '(' or ')' or '[' or ']' or '{' or '}';

    static int MatchBrace(ICSharpCode.AvalonEdit.Document.TextDocument doc, int at)
    {
        char c = doc.GetCharAt(at);
        bool forward = c is '(' or '[' or '{';
        char want = c switch { '(' => ')', ')' => '(', '[' => ']', ']' => '[', '{' => '}', _ => '{' };
        int dir = forward ? 1 : -1;
        int depth = 0;
        for (int i = at; i >= 0 && i < doc.TextLength; i += dir)
        {
            char x = doc.GetCharAt(i);
            if (x == c) depth++;
            else if (x == want)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    void ToggleSpaces()
    {
        _edit.Options.ShowSpaces = !_edit.Options.ShowSpaces;
        _edit.Options.ShowTabs = _edit.Options.ShowSpaces;
        _status.Text = _edit.Options.ShowSpaces ? "Пробелы видны." : "Пробелы скрыты.";
    }

    void ShowStats()
    {
        var s = CodeEditOps.Stats(_edit.Text);
        _status.Text = "Строк: " + s.Lines + "  слов: " + s.Words + "  знаков: " + s.Chars;
    }

    void CopyPath()
    {
        if (_doc != null && !string.IsNullOrWhiteSpace(_doc.Path))
        {
            System.Windows.Clipboard.SetText(_doc.Path);
            _status.Text = "Путь скопирован.";
        }
    }

    void Reveal()
    {
        if (_doc == null || !File.Exists(_doc.Path))
            return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + _doc.Path + "\"") { UseShellExecute = true })?.Dispose();
    }

    void CloseOthers()
    {
        if (_doc == null)
            return;
        foreach (var doc in _docs.ToList())
        {
            if (!ReferenceEquals(doc, _doc))
                CloseDoc(doc);
        }
    }

    void ReopenClosed()
    {
        if (_closed.Count == 0)
            return;
        string path = _closed[0];
        _closed.RemoveAt(0);
        if (File.Exists(path))
            OpenPath(path);
    }
}
