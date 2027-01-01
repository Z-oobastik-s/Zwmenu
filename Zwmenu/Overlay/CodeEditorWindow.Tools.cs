using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Zwmenu.Services;
using ListBox = System.Windows.Controls.ListBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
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
    readonly Border _toast = new();
    readonly TextBlock _toastText = new();
    readonly DispatcherTimer _toastWait = new() { Interval = TimeSpan.FromSeconds(3.4) };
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
    readonly TextBlock _leftNote = new();
    readonly TextBlock _rightNote = new();
    readonly TextBlock _paletteHint = new();
    readonly DockPanel _leftDock = new();
    readonly DockPanel _rightDock = new();
    readonly Grid _leftHost = new();
    readonly Grid _rightHost = new();
    readonly Grid _folderFindRow = new();
    readonly HashSet<int> _marksOn = new();
    readonly List<(string Title, string Keys, string Hint, Action Run)> _commands = new();
    readonly Dictionary<string, Border> _acts = new();
    readonly HashSet<Border> _toolBtns = new();
    Border? _findBtn;
    Border? _replaceBtn;
    Border? _paletteBtn;
    const double LeftPane = 260;
    const double RightPane = 320;
    string _leftMode = "files";
    string _rightMode = "problems";
    readonly List<string> _closed = new();

    UIElement BuildShell()
    {
        Width = 1180;
        Height = 760;
        MinWidth = 720;
        MinHeight = 480;
        BuildCommands();

        _topBar.Child = BuildTop();
        _topBar.Padding = new Thickness(8, 8, 8, 4);

        _activity.Width = 46;
        _activity.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _activity.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _activity.BorderThickness = new Thickness(0, 0, 1, 0);
        _activity.Child = BuildActivityDock();

        _left.Width = 0;
        _left.Visibility = Visibility.Collapsed;
        _left.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _left.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _left.BorderThickness = new Thickness(0, 0, 1, 0);
        _left.Child = BuildLeft();
        WrapPane(_left, left: true);

        _right.Width = 0;
        _right.Visibility = Visibility.Collapsed;
        _right.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _right.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        _right.BorderThickness = new Thickness(1, 0, 0, 0);
        _right.Child = BuildRight();
        WrapPane(_right, left: false);

        var tabsScroll = new ScrollViewer
        {
            Content = _tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 6, 0, 6)
        };
        CompareWindow.HideBars(tabsScroll);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(_edit);
        body.Children.Add(_plain);
        var ink = BuildInkPreview();
        Grid.SetColumn(ink, 0);
        body.Children.Add(ink);
        Grid.SetColumn(_rail, 1);
        body.Children.Add(_rail);

        var center = new DockPanel { Margin = new Thickness(8, 0, 0, 0) };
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
        var chrome = new DockPanel();
        DockPanel.SetDock(_topBar, Dock.Top);
        chrome.Children.Add(_topBar);

        var root = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(chrome, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(chrome);
        root.Children.Add(bottom);
        root.Children.Add(work);

        BuildPalette();
        BuildHelp();
        BuildToast();
        BuildAssist();
        _toastWait.Tick += (_, _) =>
        {
            _toastWait.Stop();
            _toast.Visibility = Visibility.Collapsed;
        };

        var host = new Grid();
        host.Children.Add(root);
        host.Children.Add(_palette);
        host.Children.Add(_help);
        host.Children.Add(_assist);
        host.Children.Add(_toast);
        return host;
    }

    StackPanel BuildTop()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(IconBtn(Glyph("E8E5"), "Открыть файл. Ctrl O", OpenDialog));
        row.Children.Add(IconBtn(Glyph("E74E", accent: true), "Сохранить файл. Ctrl S", () => Save(false), accent: true));
        row.Children.Add(IconBtn(Glyph("E768"), "Сохранить и запустить скрипт. Shift F9: от имени администратора", () => RunScript(false)));
        row.Children.Add(IconBtn(Glyph("E756"), "Открыть консоль в папке файла. F10", OpenHere));
        _findBtn = IconBtn(Glyph("E721"), "Найти. Ещё раз спрятать поиск. Ctrl F", () => ShowFind(false));
        _replaceBtn = IconBtn(Glyph("E8AB"), "Заменить. Ещё раз спрятать поиск. Ctrl H", () => ShowFind(true));
        _paletteBtn = IconBtn(Glyph("E700"), "Команды. Ещё раз закрыть список. Ctrl Shift P", ShowPalette);
        _toolBtns.Add(_findBtn);
        _toolBtns.Add(_replaceBtn);
        _toolBtns.Add(_paletteBtn);
        row.Children.Add(_findBtn);
        row.Children.Add(_replaceBtn);
        row.Children.Add(_paletteBtn);
        row.Children.Add(IconBtn(Glyph("E8E4"), "Выровнять JSON, YAML или XML", FormatDoc));
        row.Children.Add(IconBtn(Glyph("E73E"), "Проверить файл на ошибки", RunCheck));
        row.Children.Add(IconBtn(Glyph("E89F"), "Спрятать или вернуть верхнюю ленту. Ctrl Shift B", ToggleBars));
        row.Children.Add(IconBtn(Glyph("E740"), "Спрятать панели и оставить только текст. F11", ToggleZen));
        row.Children.Add(IconBtn(Glyph("E790"), "Вид редактора: шрифт, цвета, фон и перенос строк", ShowLook));
        return row;
    }

    StackPanel BuildActivity()
    {
        var col = new StackPanel { Margin = new Thickness(4, 8, 4, 8) };
        col.Children.Add(Act("files", Glyph("ED25"), "Файлы этой папки", () => ToggleLeftMode("files")));
        col.Children.Add(Act("outline", Glyph("E8FD"), "Структура файла: разделы, ключи, заголовки", () => ToggleLeftMode("outline")));
        col.Children.Add(Act("folder", Glyph("E773"), "Поиск слова во всех файлах этой папки", () => ToggleLeftMode("folder")));
        col.Children.Add(Act("problems", Glyph("E7BA"), "Список ошибок проверки", () => ToggleRightMode("problems")));
        col.Children.Add(Act("hits", Glyph("E721"), "Все совпадения поиска. Ещё раз спрятать список", ShowFindHits));
        col.Children.Add(Act("marks", Glyph("E81B"), "Закладки. Ctrl F2 ставит метку на строку", () => ToggleRightMode("marks")));
        return col;
    }

    DockPanel BuildActivityDock()
    {
        var dock = new DockPanel { LastChildFill = true };
        var reset = IconBtn(Glyph("E72C"), "Вернуть окно как при открытии: спрятать панели и поиск", ResetEditorView);
        reset.Width = 32;
        reset.Height = 32;
        reset.Margin = new Thickness(0, 8, 0, 10);
        reset.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        reset.Opacity = 0.82;
        DockPanel.SetDock(reset, Dock.Bottom);
        dock.Children.Add(reset);
        dock.Children.Add(BuildActivity());
        return dock;
    }

    Border Act(string key, UIElement icon, string hint, Action click)
    {
        var box = IconBtn(icon, hint, click);
        box.Width = 36;
        box.Height = 36;
        box.Margin = new Thickness(0, 0, 0, 6);
        box.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _acts[key] = box;
        return box;
    }

    Border IconBtn(UIElement icon, string hint, Action click, bool accent = false)
    {
        var fill = accent ? TemplateTheme.Accent : TemplateTheme.BtnBg;
        var hover = accent ? TemplateTheme.AccentHover : TemplateTheme.BtnHover;
        var box = new Border
        {
            Width = 34,
            Height = 34,
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(8),
            Background = TemplateTheme.Brush(fill),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = icon
        };
        if (icon is FrameworkElement fe)
        {
            fe.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            fe.VerticalAlignment = VerticalAlignment.Center;
        }
        box.Tag = fill;
        box.MouseEnter += (_, _) => box.Background = TemplateTheme.Brush(hover);
        box.MouseLeave += (_, _) =>
        {
            if (_acts.ContainsValue(box))
                PaintActs();
            else if (_toolBtns.Contains(box))
                PaintTools();
            else if (box.Tag is Color rest)
                box.Background = TemplateTheme.Brush(rest);
        };
        box.MouseLeftButtonUp += (_, _) => click();
        Tip(box, hint);
        return box;
    }

    void PaintActs()
    {
        foreach (var pair in _acts)
        {
            bool on = pair.Key is "files" or "outline" or "folder"
                ? _leftOpen && _leftMode == pair.Key
                : _rightOpen && _rightMode == pair.Key;
            pair.Value.Background = TemplateTheme.Brush(on ? TemplateTheme.AccentSoft : TemplateTheme.BtnBg);
        }
        PaintTools();
    }

    void PaintTools()
    {
        bool findOn = _findBar.Visibility == Visibility.Visible;
        bool replaceOn = findOn && _replaceRow.Visibility == Visibility.Visible;
        PaintTool(_findBtn, findOn && !replaceOn);
        PaintTool(_replaceBtn, replaceOn);
        PaintTool(_paletteBtn, _palette.Visibility == Visibility.Visible);
    }

    static void PaintTool(Border? box, bool on)
    {
        if (box == null)
            return;
        box.Background = TemplateTheme.Brush(on ? TemplateTheme.AccentSoft : TemplateTheme.BtnBg);
    }

    static void Tip(FrameworkElement el, string text)
    {
        TemplateTheme.Hint(el, text);
        ToolTipService.SetInitialShowDelay(el, 350);
        ToolTipService.SetBetweenShowDelay(el, 80);
        ToolTipService.SetShowDuration(el, 8000);
    }

    DockPanel BuildLeft()
    {
        var dock = _leftDock;
        dock.Margin = new Thickness(8);
        dock.LastChildFill = true;
        _leftTitle.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _leftTitle.FontWeight = FontWeights.SemiBold;
        _leftTitle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_leftTitle, Dock.Top);

        _folderFind.Margin = new Thickness(0);
        _folderFind.VerticalAlignment = VerticalAlignment.Center;
        Tip(_folderFind, "Слово для поиска в файлах этой папки");
        _folderFind.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                SearchFolder();
                e.Handled = true;
            }
        };
        var findBtn = TemplateTheme.Pill("Найти", SearchFolder, accent: true, hint: "Искать это слово в папке");
        findBtn.Margin = new Thickness(6, 0, 0, 0);
        findBtn.VerticalAlignment = VerticalAlignment.Center;
        Tip(findBtn, "Искать это слово в файлах текущей папки");
        _folderFindRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _folderFindRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _folderFindRow.Margin = new Thickness(0, 0, 0, 8);
        _folderFindRow.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_folderFind, 0);
        Grid.SetColumn(findBtn, 1);
        _folderFindRow.Children.Add(_folderFind);
        _folderFindRow.Children.Add(findBtn);
        DockPanel.SetDock(_folderFindRow, Dock.Top);

        _leftNote.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _leftNote.TextWrapping = TextWrapping.Wrap;
        _leftNote.Margin = new Thickness(2, 4, 2, 8);
        _leftNote.Visibility = Visibility.Collapsed;

        _files.MouseLeftButtonUp += (_, _) => OpenListed();
        _outline.MouseLeftButtonUp += (_, _) => JumpOutline();
        _folderHits.MouseLeftButtonUp += (_, _) => OpenFolderHit();
        StretchList(_files);
        StretchList(_outline);
        StretchList(_folderHits);
        WrapHits(_folderHits);
        CompareWindow.HideBars(_files);
        CompareWindow.HideBars(_outline);
        CompareWindow.HideBars(_folderHits);

        DockPanel.SetDock(_leftNote, Dock.Top);
        dock.Children.Add(_leftTitle);
        dock.Children.Add(_folderFindRow);
        dock.Children.Add(_leftNote);
        return dock;
    }

    DockPanel BuildRight()
    {
        var dock = _rightDock;
        dock.Margin = new Thickness(8);
        dock.LastChildFill = true;
        _rightTitle.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _rightTitle.FontWeight = FontWeights.SemiBold;
        _rightTitle.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_rightTitle, Dock.Top);
        _rightNote.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _rightNote.TextWrapping = TextWrapping.Wrap;
        _rightNote.Margin = new Thickness(2, 4, 2, 8);
        _rightNote.Visibility = Visibility.Collapsed;
        _hitsList.MouseLeftButtonUp += (_, _) => JumpHit();
        _bookmarks.MouseLeftButtonUp += (_, _) => JumpMarkItem();
        StretchList(_hitsList);
        StretchList(_bookmarks);
        StretchList(_problems);
        CompareWindow.HideBars(_hitsList);
        CompareWindow.HideBars(_bookmarks);
        DockPanel.SetDock(_rightNote, Dock.Top);
        dock.Children.Add(_rightTitle);
        dock.Children.Add(_rightNote);
        return dock;
    }

    static void WrapHits(ListBox list)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.MarginProperty, new Thickness(2, 3, 2, 3));
        list.ItemTemplate = new DataTemplate { VisualTree = text };
    }

    static void StretchList(ListBox list)
    {
        list.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        list.VerticalAlignment = VerticalAlignment.Stretch;
        list.MinHeight = 120;
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Hidden);
    }

    void PutLeft(UIElement? body)
    {
        for (int i = _leftDock.Children.Count - 1; i >= 0; i--)
        {
            var child = _leftDock.Children[i];
            if (!ReferenceEquals(child, _leftTitle) && !ReferenceEquals(child, _folderFindRow) && !ReferenceEquals(child, _leftNote))
                _leftDock.Children.RemoveAt(i);
        }
        if (body == null)
            return;
        _leftDock.Children.Add(body);
    }

    void PutRight(UIElement? body)
    {
        for (int i = _rightDock.Children.Count - 1; i >= 0; i--)
        {
            var child = _rightDock.Children[i];
            if (!ReferenceEquals(child, _rightTitle) && !ReferenceEquals(child, _rightNote))
                _rightDock.Children.RemoveAt(i);
        }
        if (body == null)
            return;
        _rightDock.Children.Add(body);
    }

    void ToggleLeftMode(string mode)
    {
        if (_leftOpen && _leftMode == mode)
            ToggleLeft();
        else
        {
            _leftOpen = true;
            Slide(_left, _leftWidth);
            ShowLeft(mode);
        }
        PaintActs();
    }

    void ToggleRightMode(string mode)
    {
        if (_rightOpen && _rightMode == mode)
            ToggleRight();
        else
        {
            _rightOpen = true;
            Slide(_right, _rightWidth);
            ShowRight(mode);
        }
        PaintActs();
    }

    void ToggleLeft()
    {
        _leftOpen = !_leftOpen;
        if (_leftOpen)
            ShowLeft(_leftMode);
        Slide(_left, _leftOpen ? _leftWidth : 0);
        PaintActs();
    }

    void ToggleRight()
    {
        _rightOpen = !_rightOpen;
        if (_rightOpen)
            ShowRight(_rightMode);
        Slide(_right, _rightOpen ? _rightWidth : 0);
        PaintActs();
    }

    void ToggleBars()
    {
        _barOpen = !_barOpen;
        _topBar.Visibility = _barOpen ? Visibility.Visible : Visibility.Collapsed;
        if (!_barOpen)
            ShowToast("Лента скрыта. Ctrl Shift B возвращает её.");
    }

    void ToggleZen()
    {
        _zen = !_zen;
        _activity.Visibility = _zen ? Visibility.Collapsed : Visibility.Visible;
        _left.Visibility = _zen || !_leftOpen ? Visibility.Collapsed : Visibility.Visible;
        _right.Visibility = _zen || !_rightOpen ? Visibility.Collapsed : Visibility.Visible;
        _topBar.Visibility = _zen || !_barOpen ? Visibility.Collapsed : Visibility.Visible;
        if (_zen)
            ShowToast("Только текст. Escape или F11 возвращает панели.");
        else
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
        _folderFindRow.Visibility = mode == "folder" ? Visibility.Visible : Visibility.Collapsed;
        _leftNote.Visibility = Visibility.Collapsed;
        if (mode == "files")
        {
            FillFiles();
            PutLeft(_files.Items.Count == 0 ? null : _files);
        }
        else if (mode == "outline")
        {
            _leftTitle.Text = "Структура";
            RefreshOutline();
        }
        else
        {
            _leftTitle.Text = "Поиск в папке";
            if (_folderHits.Items.Count == 0)
            {
                _leftNote.Text = "Введите слово и нажмите Найти. Поиск идёт по файлам папки открытого файла.";
                _leftNote.Visibility = Visibility.Visible;
            }
            PutLeft(_folderHits);
            _folderFind.Focus();
        }
        PaintActs();
    }

    void ShowRight(string mode)
    {
        _rightMode = mode;
        _rightNote.Visibility = Visibility.Collapsed;
        if (mode == "problems")
        {
            _rightTitle.Text = "Проверка";
            if (_problems.Items.Count == 0)
            {
                _rightNote.Text = "Нажмите кнопку проверки сверху. Если ошибок нет, список останется пустым.";
                _rightNote.Visibility = Visibility.Visible;
                PutRight(null);
            }
            else
                PutRight(_problems);
        }
        else if (mode == "hits")
        {
            _rightTitle.Text = "Совпадения";
            FillHitsQuiet();
        }
        else
        {
            _rightTitle.Text = "Закладки";
            FillMarks();
        }
        PaintActs();
    }

    void RefreshSide()
    {
        if (_leftOpen)
            ShowLeft(_leftMode);
        FillMarks();
        if (_rightOpen && _rightMode == "problems")
            ShowRight("problems");
        if (_rightOpen && _rightMode == "hits")
            FillHitsQuiet();
        if (_rightOpen && _rightMode == "marks")
            FillMarks();
    }

    void FillFiles()
    {
        _files.Items.Clear();
        var paths = new List<string>();
        string? dir = CurrentDir();
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            _leftTitle.Text = "Файлы";
            foreach (var doc in _docs)
            {
                string name = string.IsNullOrWhiteSpace(doc.Path) ? "Новый файл" : System.IO.Path.GetFileName(doc.Path);
                if (doc.Dirty)
                    name += " *";
                _files.Items.Add(name);
                paths.Add(doc.Path);
            }
            _files.Tag = paths;
            if (_files.Items.Count == 0)
            {
                _leftNote.Text = "Откройте файл, чтобы увидеть остальные файлы его папки.";
                _leftNote.Visibility = Visibility.Visible;
            }
            return;
        }

        _leftTitle.Text = System.IO.Path.GetFileName(dir.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        try
        {
            foreach (string path in Directory.EnumerateFiles(dir).OrderBy(p => System.IO.Path.GetFileName(p), StringComparer.CurrentCultureIgnoreCase))
            {
                string name = System.IO.Path.GetFileName(path);
                var open = _docs.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
                if (open is { Dirty: true })
                    name += " *";
                _files.Items.Add(name);
                paths.Add(path);
                if (paths.Count >= 500)
                    break;
            }
        }
        catch
        {
            _leftNote.Text = "Папку прочитать не удалось.";
            _leftNote.Visibility = Visibility.Visible;
        }
        _files.Tag = paths;
        int at = paths.FindIndex(p => _doc != null && string.Equals(p, _doc.Path, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
            _files.SelectedIndex = at;
        if (_files.Items.Count == 0)
        {
            _leftNote.Text = "В этой папке нет файлов.";
            _leftNote.Visibility = Visibility.Visible;
        }
    }

    void OpenListed()
    {
        if (_files.SelectedIndex < 0 || _files.Tag is not List<string> paths)
            return;
        if (_files.SelectedIndex >= paths.Count)
            return;
        string path = paths[_files.SelectedIndex];
        if (string.IsNullOrWhiteSpace(path))
            return;
        if (!CodeFiles.CanEdit(path))
        {
            ShowToast("Этот файл редактор не открывает.");
            return;
        }
        OpenPath(path);
    }

    void RefreshOutline()
    {
        if (!_leftOpen || _leftMode != "outline")
            return;
        _outline.Items.Clear();
        _outline.Tag = null;
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
        {
            _leftNote.Text = "Для этого файла структура недоступна.";
            _leftNote.Visibility = Visibility.Visible;
            PutLeft(null);
            return;
        }
        var items = CodeOutline.Build(_edit.Text, _doc.Lang);
        foreach (var item in items)
            _outline.Items.Add(new string(' ', item.Depth * 2) + item.Title + "   " + item.Line);
        _outline.Tag = items;
        if (items.Count == 0)
        {
            _leftNote.Text = "В этом файле нет разделов. Структура видит ключи JSON и YAML, теги, заголовки и строки вида === Имя ===.";
            _leftNote.Visibility = Visibility.Visible;
            PutLeft(null);
            return;
        }
        _leftNote.Visibility = Visibility.Collapsed;
        PutLeft(_outline);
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
        string? dir = CurrentDir();
        if (string.IsNullOrWhiteSpace(dir))
        {
            ShowToast("Сначала откройте файл или папку.");
            return;
        }
        if (string.IsNullOrWhiteSpace(_folderFind.Text))
        {
            ShowToast("Введите слово для поиска в папке.");
            _folderFind.Focus();
            return;
        }
        var hits = CodeEditOps.FindInFolder(dir, _folderFind.Text, _matchCase.IsChecked == true);
        _folderHits.Items.Clear();
        foreach (var hit in hits)
            _folderHits.Items.Add(System.IO.Path.GetFileName(hit.Path) + ":" + hit.Line + "  " + hit.Text);
        _folderHits.Tag = hits;
        if (hits.Count == 0)
        {
            _leftNote.Text = "В этой папке такого слова нет.";
            _leftNote.Visibility = Visibility.Visible;
        }
        else
            _leftNote.Visibility = Visibility.Collapsed;
        PutLeft(_folderHits);
        ShowToast(hits.Count == 0 ? "В папке ничего не найдено." : "В папке найдено: " + hits.Count);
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

    void ShowFindHits()
    {
        if (_rightOpen && _rightMode == "hits")
        {
            ToggleRight();
            return;
        }

        if (_findBar.Visibility != Visibility.Visible)
            ShowFind(false);
        _rightOpen = true;
        Slide(_right, _rightWidth);
        ShowRight("hits");
        PaintActs();
    }

    void ShowAllHits()
    {
        try
        {
            if (_rightOpen && _rightMode == "hits")
            {
                ToggleRight();
                return;
            }

            FillHitsQuiet();
            _rightOpen = true;
            Slide(_right, _rightWidth);
            ShowRight("hits");
            PaintActs();
        }
        catch (Exception ex)
        {
            ShowToast("Выражение: " + CodeSay.From(ex));
        }
    }

    void ResetEditorView()
    {
        if (_zen)
            ToggleZen();
        if (!_barOpen)
            ToggleBars();
        HideFind();
        _manyBar.Visibility = Visibility.Collapsed;
        _gotoBar.Visibility = Visibility.Collapsed;
        _palette.Visibility = Visibility.Collapsed;
        _help.Visibility = Visibility.Collapsed;
        HideAssist();
        _hint.IsOpen = false;
        if (_leftOpen)
        {
            _leftOpen = false;
            Slide(_left, 0);
        }
        if (_rightOpen)
        {
            _rightOpen = false;
            Slide(_right, 0);
        }
        PaintActs();
        ShowToast("Окно снова как при открытии.");
        KeepCaret();
        _edit.Focus();
    }

    void FillHitsQuiet()
    {
        _hitsList.Items.Clear();
        _hitsList.Tag = null;
        if (string.IsNullOrEmpty(_find.Text))
        {
            _rightNote.Text = "Откройте поиск сверху или Ctrl F и введите слово. Здесь появятся все совпадения.";
            _rightNote.Visibility = Visibility.Visible;
            PutRight(null);
            return;
        }
        try
        {
            var hits = Hits();
            foreach (var hit in hits.Take(400))
            {
                var line = _edit.Document.GetLineByOffset(hit.At);
                _hitsList.Items.Add("Строка " + line.LineNumber + ": " + _edit.Document.GetText(line).Trim());
            }
            _hitsList.Tag = hits;
            if (hits.Count == 0)
            {
                _rightNote.Text = "Совпадений нет.";
                _rightNote.Visibility = Visibility.Visible;
                PutRight(null);
            }
            else
            {
                _rightNote.Visibility = Visibility.Collapsed;
                PutRight(_hitsList);
            }
        }
        catch (Exception ex)
        {
            _rightNote.Text = "Выражение: " + CodeSay.From(ex);
            _rightNote.Visibility = Visibility.Visible;
            PutRight(null);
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
        ShowToast(_marksOn.Contains(line) ? "Закладка на строке " + line : "Закладка снята");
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
        if (!_rightOpen || _rightMode != "marks")
            return;
        if (_bookmarks.Items.Count == 0)
        {
            _rightNote.Text = "Закладок пока нет. Поставьте курсор на строку и нажмите Ctrl F2.";
            _rightNote.Visibility = Visibility.Visible;
            PutRight(null);
        }
        else
        {
            _rightNote.Visibility = Visibility.Collapsed;
            PutRight(_bookmarks);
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
        void Add(string title, string keys, string hint, Action run) => _commands.Add((title, keys, hint, run));
        Add("Открыть", "Ctrl O", "Открыть файл с диска.", OpenDialog);
        Add("Новый файл", "Ctrl N", "Создать пустую вкладку.", NewDoc);
        Add("Сохранить", "Ctrl S", "Записать текущий файл.", () => Save(false));
        Add("Сохранить как", "Ctrl Shift S", "Записать файл под новым именем.", () => Save(true));
        Add("Сохранить все", "Ctrl Alt S", "Записать все открытые вкладки.", SaveAll);
        Add("Перечитать с диска", "F5", "Заново открыть файл, если его изменили снаружи.", ReloadNow);
        Add("Сохранить и запустить", "F9", "Записать скрипт и запустить его в консоли, которая останется открытой.", () => RunScript(false));
        Add("Запустить от имени администратора", "Shift F9", "Записать скрипт и запустить его с правами администратора.", () => RunScript(true));
        Add("Консоль в папке файла", "F10", "Открыть командную строку в папке текущего файла.", OpenHere);
        Add("Сохранять в UTF 8", "", "Дальше сохранять этот файл в UTF 8.", () => SetEncoding("UTF 8"));
        Add("Сохранять в Windows 1251", "", "Дальше сохранять этот файл в Windows 1251.", () => SetEncoding("Windows 1251"));
        Add("Переводы строк LF", "", "При сохранении ставить переводы строк LF.", () => SetNewLine("\n"));
        Add("Переводы строк CRLF", "", "При сохранении ставить переводы строк CRLF.", () => SetNewLine("\r\n"));
        Add("К строке", "Ctrl G", "Перейти к номеру строки. Ещё раз спрятать поле.", ShowGoto);
        Add("Найти", "Ctrl F", "Найти слово в этом файле. Ещё раз спрятать поиск.", () => ShowFind(false));
        Add("Заменить", "Ctrl H", "Найти слово и заменить его. Ещё раз спрятать поиск.", () => ShowFind(true));
        Add("Несколько замен", "Ctrl Shift F", "Заменить сразу несколько пар было и стало.", ToggleMany);
        Add("Формат документа", "", "Выровнять отступы JSON, YAML или XML.", FormatDoc);
        Add("Проверить", "", "Проверить файл и показать ошибки.", RunCheck);
        Add("Следующая ошибка", "F8", "Перейти к следующей ошибке проверки.", () => JumpIssue(1));
        Add("Предыдущая ошибка", "Shift F8", "Перейти к предыдущей ошибке проверки.", () => JumpIssue(-1));
        Add("Перенос строк", "", "Включить или выключить перенос длинных строк.", ToggleWrap);
        Add("Вид редактора", "", "Настроить шрифт, фон, цвета и стиль подсветки.", ShowLook);
        Add("Дублировать строку", "Ctrl D", "Скопировать текущую строку или выделенный текст.", DuplicateLine);
        Add("Следующее вхождение", "Ctrl Shift D", "Добавить курсор на следующее такое же слово.", () => _multi.AddNextOccurrence());
        Add("Все вхождения слова", "Ctrl Shift L", "Выделить все такие же слова.", () => _multi.SelectAllOccurrences());
        Add("Курсор строкой выше", "Ctrl Alt Up", "Добавить курсор на строку выше.", () => _multi.AddVertical(-1));
        Add("Курсор строкой ниже", "Ctrl Alt Down", "Добавить курсор на строку ниже.", () => _multi.AddVertical(1));
        Add("Строку вверх", "Ctrl Up", "Поднять текущую строку.", () => MoveLine(-1));
        Add("Строку вниз", "Ctrl Down", "Опустить текущую строку.", () => MoveLine(1));
        Add("Комментарий строки", "Ctrl /", "Закомментировать или открыть текущую строку.", ToggleComment);
        Add("Сортировать строки А Я", "", "Отсортировать строки по алфавиту.", () => Transform(t => CodeEditOps.SortLines(t, false)));
        Add("Сортировать строки Я А", "", "Отсортировать строки в обратном порядке.", () => Transform(t => CodeEditOps.SortLines(t, true)));
        Add("Уникальные строки", "", "Убрать повторяющиеся строки.", () => Transform(CodeEditOps.UniqueLines));
        Add("Перевернуть строки", "", "Развернуть порядок строк.", () => Transform(CodeEditOps.ReverseLines));
        Add("Убрать пустые строки", "", "Удалить пустые строки.", () => Transform(CodeEditOps.DropEmpty));
        Add("Обрезать пробелы справа", "", "Убрать пробелы в конце строк.", () => Transform(CodeEditOps.TrimRight));
        Add("Склеить строки", "", "Склеить текст в одну строку.", () => Transform(CodeEditOps.JoinLines));
        Add("Верхний регистр", "", "Сделать выделенный текст заглавным.", () => TransformSel(CodeEditOps.Upper));
        Add("Нижний регистр", "", "Сделать выделенный текст строчным.", () => TransformSel(CodeEditOps.Lower));
        Add("Как заголовок", "", "Сделать первые буквы слов заглавными.", () => TransformSel(CodeEditOps.Title));
        Add("Табы в пробелы", "", "Заменить табы пробелами.", () => Transform(t => CodeEditOps.TabsToSpaces(t, _edit.Options.IndentationSize)));
        Add("Пробелы в табы", "", "Заменить ведущие пробелы табами.", () => Transform(t => CodeEditOps.SpacesToTabs(t, _edit.Options.IndentationSize)));
        Add("Сжать JSON", "", "Убрать лишние пробелы в JSON.", MinifyJson);
        Add("Кодировать Base64", "", "Закодировать выделенный текст в Base64.", () => TransformSel(CodeEditOps.ToBase64));
        Add("Раскодировать Base64", "", "Раскодировать выделенный текст из Base64.", () => TransformSel(Safe64));
        Add("Кодировать адрес", "", "Закодировать выделенный текст для адреса.", () => TransformSel(CodeEditOps.UrlEncode));
        Add("Раскодировать адрес", "", "Раскодировать выделенный адрес.", () => TransformSel(CodeEditOps.UrlDecode));
        Add("Кодировать HTML", "", "Заменить спецзнаки HTML на коды.", () => TransformSel(CodeEditOps.HtmlEncode));
        Add("Раскодировать HTML", "", "Вернуть спецзнаки HTML из кодов.", () => TransformSel(CodeEditOps.HtmlDecode));
        Add("Показать пробелы", "", "Показать или скрыть пробелы и табы.", ToggleSpaces);
        Add("Закладка", "Ctrl F2", "Поставить или снять закладку на текущей строке.", ToggleBookmark);
        Add("К парной скобке", "Ctrl ]", "Перейти к парной скобке.", JumpBracket);
        Add("Статистика", "", "Показать число строк, слов и знаков.", ShowStats);
        Add("Копировать путь", "", "Скопировать полный путь файла.", CopyPath);
        Add("Открыть папку файла", "", "Показать файл в проводнике.", Reveal);
        Add("Закрыть другие вкладки", "", "Оставить только текущую вкладку.", CloseOthers);
        Add("Вернуть закрытую вкладку", "", "Снова открыть последнюю закрытую вкладку.", ReopenClosed);
        Add("Файлы папки", "", "Показать файлы папки открытого файла.", () => ToggleLeftMode("files"));
        Add("Поиск в папке", "", "Искать слово во всех файлах этой папки.", () => ToggleLeftMode("folder"));
        Add("Структура файла", "", "Показать разделы и ключи текущего файла.", () => ToggleLeftMode("outline"));
        Add("Вернуть ленту", "Ctrl Shift B", "Снова показать верхние кнопки.", ToggleBars);
        Add("Справка по клавишам", "F1", "Показать основные сочетания клавиш. Ещё раз закрыть.", ShowHelp);
        Add("Вернуть окно", "", "Спрятать панели, поиск и списки. Файл остаётся открытым.", ResetEditorView);
        Add("Режим дзен", "F11", "Оставить только текст без панелей.", ToggleZen);
    }

    void BuildPalette()
    {
        _palette.Visibility = Visibility.Collapsed;
        _palette.Background = TemplateTheme.Brush(Color.FromArgb(0xCC, 0x08, 0x09, 0x0B));
        var card = new Border
        {
            Width = 560,
            MaxHeight = 480,
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 64, 0, 0)
        };
        var stack = new DockPanel();
        var title = new TextBlock
        {
            Text = "Команды",
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Margin = new Thickness(0, 0, 0, 8)
        };
        DockPanel.SetDock(title, Dock.Top);
        _paletteFind.Margin = new Thickness(0, 0, 0, 8);
        Tip(_paletteFind, "Начните печатать название команды");
        DockPanel.SetDock(_paletteFind, Dock.Top);
        _paletteFind.TextChanged += (_, _) => FillPalette();
        _paletteFind.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { RunPalette(); e.Handled = true; }
            if (e.Key == Key.Down) { MovePalette(1); e.Handled = true; }
            if (e.Key == Key.Up) { MovePalette(-1); e.Handled = true; }
            if (e.Key == Key.Escape) { _palette.Visibility = Visibility.Collapsed; PaintTools(); e.Handled = true; }
        };
        _paletteHint.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _paletteHint.TextWrapping = TextWrapping.Wrap;
        _paletteHint.Margin = new Thickness(0, 8, 0, 0);
        _paletteHint.MinHeight = 36;
        DockPanel.SetDock(_paletteHint, Dock.Bottom);
        _paletteList.MaxHeight = 300;
        _paletteList.MouseLeftButtonUp += (_, _) => RunPalette();
        _paletteList.SelectionChanged += (_, _) => ShowPaletteHint();
        _paletteList.MouseMove += PaletteHover;
        CompareWindow.HideBars(_paletteList);
        stack.Children.Add(title);
        stack.Children.Add(_paletteFind);
        stack.Children.Add(_paletteHint);
        stack.Children.Add(_paletteList);
        card.Child = stack;
        _palette.Child = card;
        _palette.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _palette)
            {
                _palette.Visibility = Visibility.Collapsed;
                PaintTools();
            }
        };
    }

    void ShowPalette()
    {
        if (_palette.Visibility == Visibility.Visible)
        {
            _palette.Visibility = Visibility.Collapsed;
            PaintTools();
            _edit.Focus();
            return;
        }

        _palette.Visibility = Visibility.Visible;
        _paletteFind.Text = "";
        FillPalette();
        _paletteFind.Focus();
        PaintTools();
    }

    void FillPalette()
    {
        string q = _paletteFind.Text.Trim();
        _paletteList.Items.Clear();
        foreach (var cmd in _commands)
        {
            if (q.Length > 0
                && cmd.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                && cmd.Hint.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            _paletteList.Items.Add(new PaletteItem(cmd.Title, cmd.Keys, cmd.Hint));
        }
        if (_paletteList.Items.Count > 0)
            _paletteList.SelectedIndex = 0;
        ShowPaletteHint();
    }

    void ShowPaletteHint()
    {
        _paletteHint.Text = _paletteList.SelectedItem is PaletteItem item
            ? item.Hint
            : "Выберите команду. Стрелки двигают список, Enter запускает.";
    }

    void PaletteHover(object sender, MouseEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(_paletteList, e.GetPosition(_paletteList));
        DependencyObject? node = hit?.VisualHit;
        while (node != null && node is not ListBoxItem)
            node = VisualTreeHelper.GetParent(node);
        if (node is ListBoxItem row && row.DataContext is PaletteItem item)
            _paletteHint.Text = item.Hint + (item.Keys.Length == 0 ? "" : "  " + item.Keys);
        else if (node is ListBoxItem row2 && row2.Content is PaletteItem item2)
            _paletteHint.Text = item2.Hint + (item2.Keys.Length == 0 ? "" : "  " + item2.Keys);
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
        if (_paletteList.SelectedItem is not PaletteItem item)
            return;
        var cmd = _commands.FirstOrDefault(c => c.Title == item.Title);
        _palette.Visibility = Visibility.Collapsed;
        PaintTools();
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
                "Ctrl D: дублировать строку. Ctrl Shift D: следующее такое же слово. Ctrl Shift L: все такие слова.",
                "Ctrl Alt вверх или вниз: курсор на соседней строке.",
                "Ctrl вверх или вниз: передвинуть текущую строку.",
                "Двойной щелчок выделяет слово, тройной строку, четыре щелчка весь текст.",
                "Alt и протяжка: прямоугольное выделение столбца.",
                "Ctrl B и Ctrl J: левая и правая панели.",
                "Ctrl Shift P: все команды. Ctrl Shift B: верхняя лента. Ctrl Z отменяет. Ctrl Shift Z или Ctrl Y повторяет. F8: следующая ошибка. F5: перечитать файл. F9: сохранить и запустить скрипт. F10: консоль в папке файла. F11: только текст. Escape снимает лишние курсоры.",
                "Край панели можно потянуть мышью. Правая кнопка в тексте открывает перевод и объяснение параметра."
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

    void ShowHelp() =>
        _help.Visibility = _help.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    void BuildToast()
    {
        _toast.Visibility = Visibility.Collapsed;
        _toast.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _toast.VerticalAlignment = VerticalAlignment.Bottom;
        _toast.Margin = new Thickness(16, 0, 16, 36);
        _toast.Padding = new Thickness(14, 8, 14, 8);
        _toast.CornerRadius = new CornerRadius(8);
        _toast.Background = TemplateTheme.Brush(TemplateTheme.BgPanel);
        _toast.BorderBrush = TemplateTheme.Brush(TemplateTheme.AccentText);
        _toast.BorderThickness = new Thickness(1);
        _toast.IsHitTestVisible = false;
        _toastText.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _toastText.FontSize = 13;
        _toastText.TextWrapping = TextWrapping.Wrap;
        _toastText.MaxWidth = 520;
        _toast.Child = _toastText;
    }

    void ShowToast(string text)
    {
        _toastText.Text = text;
        _toast.Visibility = Visibility.Visible;
        _toastWait.Stop();
        _toastWait.Start();
        _status.Text = text;
    }

    void PlaceOnUserScreen()
    {
        if (WindowState == WindowState.Maximized)
            return;
        var cursor = System.Windows.Forms.Cursor.Position;
        var work = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        Point tl = RadialLayout.DeviceToDip(this, work.Left, work.Top);
        Point br = RadialLayout.DeviceToDip(this, work.Right, work.Bottom);
        double workW = Math.Max(320, br.X - tl.X);
        double workH = Math.Max(240, br.Y - tl.Y);
        MinWidth = Math.Min(720, Math.Max(520, workW - 16));
        MinHeight = Math.Min(480, Math.Max(360, workH - 16));
        Width = Math.Max(MinWidth, Math.Min(1180, workW - 36));
        Height = Math.Max(MinHeight, Math.Min(760, workH - 28));
        Left = tl.X + Math.Max(8, (workW - Width) / 2);
        Top = tl.Y + Math.Max(8, (workH - Height) / 2);
        if (Left + Width > br.X - 8)
            Left = Math.Max(tl.X + 8, br.X - Width - 8);
        if (Top + Height > br.Y - 8)
            Top = Math.Max(tl.Y + 8, br.Y - Height - 8);
        if (Left < tl.X + 8)
            Left = tl.X + 8;
        if (Top < tl.Y + 8)
            Top = tl.Y + 8;
        WindowState = WindowState.Maximized;
    }

    bool CanEditText() => _doc != null && !_doc.Schematic && !_doc.PlainOnly;

    void Transform(Func<string, string> op)
    {
        if (!CanEditText())
            return;
        try { _edit.Document.Text = op(_edit.Text); }
        catch (Exception ex) { ShowToast(CodeSay.From(ex)); }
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
        catch (Exception ex) { ShowToast(CodeSay.From(ex)); }
    }

    string Safe64(string text)
    {
        try { return CodeEditOps.FromBase64(text); }
        catch { ShowToast("Это не Base64."); return text; }
    }

    void MinifyJson()
    {
        if (!CanEditText() || _doc?.Lang != "json")
        {
            ShowToast("Сжатие есть для JSON.");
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
        ShowToast(_edit.Options.ShowSpaces ? "Пробелы видны." : "Пробелы скрыты.");
    }

    void ShowStats()
    {
        var s = CodeEditOps.Stats(_edit.Text);
        ShowToast("Строк: " + s.Lines + ", слов: " + s.Words + ", знаков: " + s.Chars);
    }

    string? CurrentDir()
    {
        if (_doc != null && !string.IsNullOrWhiteSpace(_doc.Path))
        {
            string? dir = System.IO.Path.GetDirectoryName(_doc.Path);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                return dir;
        }
        if (!string.IsNullOrWhiteSpace(_browseDir) && Directory.Exists(_browseDir))
            return _browseDir;
        return null;
    }

    void RunScript(bool admin)
    {
        if (_doc == null || _doc.Schematic)
        {
            ShowToast("Сначала откройте скрипт.");
            return;
        }
        if (_doc.Dirty || string.IsNullOrWhiteSpace(_doc.Path))
        {
            if (!Save(false))
                return;
        }
        if (_doc == null || !CodeRun.CanRun(_doc.Path))
        {
            CodeAskWindow.Note(this, "Редактор", "Этот файл можно править, а запускать из редактора пока не из чего.");
            KeepCaret();
            return;
        }
        string? error = CodeRun.Start(_doc.Path, admin);
        if (error != null)
            CodeAskWindow.Note(this, "Редактор", error);
        else
            ShowToast(admin ? "Скрипт запущен с правами администратора." : "Скрипт запущен. Консоль останется открытой.");
        KeepCaret();
    }

    void OpenHere()
    {
        string? dir = CurrentDir();
        if (string.IsNullOrWhiteSpace(dir))
        {
            ShowToast("Сначала откройте файл или папку.");
            return;
        }
        try
        {
            FolderConsole.Launch(dir, false);
            ShowToast("Консоль открыта в папке файла.");
        }
        catch (Exception ex)
        {
            CodeAskWindow.Note(this, "Редактор", "Консоль не открылась: " + ex.Message);
        }
        KeepCaret();
    }

    void CopyPath()
    {
        if (_doc != null && !string.IsNullOrWhiteSpace(_doc.Path))
        {
            System.Windows.Clipboard.SetText(_doc.Path);
            ShowToast("Путь скопирован.");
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

    static TextBlock Glyph(string hex, bool accent = false)
    {
        return new TextBlock
        {
            Text = char.ConvertFromUtf32(Convert.ToInt32(hex, 16)),
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 16,
            Foreground = TemplateTheme.Brush(accent ? TemplateTheme.AccentText : TemplateTheme.Fg),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    sealed class PaletteItem
    {
        public PaletteItem(string title, string keys, string hint)
        {
            Title = title;
            Keys = keys;
            Hint = hint;
        }

        public string Title { get; }
        public string Keys { get; }
        public string Hint { get; }

        public override string ToString() => Keys.Length == 0 ? Title : Title + "    " + Keys;
    }
}
