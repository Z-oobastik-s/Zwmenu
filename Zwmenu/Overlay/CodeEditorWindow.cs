using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Rendering;
using Zwmenu.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using DragEventArgs = System.Windows.DragEventArgs;
using ListBox = System.Windows.Controls.ListBox;
using MessageBox = System.Windows.MessageBox;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Редактор конфигов, кода и схем. Несколько вкладок, поиск, замена и проверка.</summary>
public sealed partial class CodeEditorWindow : Window
{
    static CodeEditorWindow? _open;

    readonly List<Doc> _docs = new();
    readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    internal static readonly FontFamily CodeFont = LoadCodeFont();
    readonly CodeGlyphFallback _glyphs = new(CodeFont);
    readonly CodeYamlPainter _yamlPaint = new();
    readonly CodeRolePainter _rolePaint = new();
    readonly TextEditor _edit = new();
    readonly TextBox _plain = new();
    readonly TextBlock _status = new();
    readonly ListBox _problems = TemplateTheme.DarkList();
    readonly TextBox _find = TemplateTheme.Field();
    readonly TextBox _replace = TemplateTheme.Field();
    readonly TextBox _many = TemplateTheme.Field(true);
    readonly TextBox _goto = TemplateTheme.Field();
    readonly CheckBox _matchCase = TemplateTheme.Tick("Учитывать регистр");
    readonly CheckBox _whole = TemplateTheme.Tick("Слово целиком");
    readonly CheckBox _regex = TemplateTheme.Tick("Выражение");
    readonly CheckBox _inSel = TemplateTheme.Tick("В выделении");
    readonly Border _findBar;
    readonly Border _manyBar;
    readonly Border _gotoBar;
    DockPanel _replaceRow = new();
    readonly Popup _hint = new();
    readonly ListBox _hintList = TemplateTheme.DarkList();
    readonly TextBlock _hintHead = new();
    readonly TextBlock _hintFoot = new();
    readonly List<HintChoice> _hintItems = new();
    int _hintAt;
    readonly Popup _recentPop = new();
    readonly ListBox _recentList = TemplateTheme.DarkList();
    readonly HitPainter _hits = new();
    readonly IssuePainter _marks = new();
    readonly BracePainter _braces = new();
    readonly CodeMultiCaret _multi = new();
    readonly DispatcherTimer _check = new() { Interval = TimeSpan.FromMilliseconds(320) };
    readonly DispatcherTimer _foldWait = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly DispatcherTimer _watchWait = new() { Interval = TimeSpan.FromMilliseconds(280) };
    readonly List<string> _recent = new();
    readonly JsonSerializerOptions _jsonPretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    FoldingManager? _fold;
    FileSystemWatcher? _watch;
    Doc? _doc;
    string _browseDir = "";
    bool _loading;
    bool _wrap;
    int _findAt = -1;
    double _font = 14;
    bool _zen;
    bool _leftOpen;
    bool _rightOpen;
    bool _barOpen = true;

    public static void ShowFile(string path)
    {
        var app = Application.Current;
        if (app == null || string.IsNullOrWhiteSpace(path))
            return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => ShowFile(path));
            return;
        }
        var win = Ensure();
        win.OpenPath(path);
        WindowFront.Bring(win);
    }

    public static void ShowPath(string path)
    {
        var app = Application.Current;
        if (app == null || string.IsNullOrWhiteSpace(path))
            return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => ShowPath(path));
            return;
        }
        string full = Path.GetFullPath(path);
        if (Directory.Exists(full))
            ShowFolder(full);
        else
            ShowFile(full);
    }

    public static void ShowFolder(string dir)
    {
        var app = Application.Current;
        if (app == null || string.IsNullOrWhiteSpace(dir))
            return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(() => ShowFolder(dir));
            return;
        }
        var win = Ensure();
        win.OpenFolder(dir);
        WindowFront.Bring(win);
    }

    public static void ShowEmpty()
    {
        var app = Application.Current;
        if (app == null)
            return;
        if (!app.Dispatcher.CheckAccess())
        {
            app.Dispatcher.BeginInvoke(ShowEmpty);
            return;
        }
        var win = Ensure();
        if (win._docs.Count == 0)
            win.NewDoc();
        WindowFront.Bring(win);
    }

    static CodeEditorWindow Ensure()
    {
        if (_open == null)
        {
            _open = new CodeEditorWindow();
            _open.Show();
            _open.WindowState = WindowState.Maximized;
        }
        if (_open.WindowState == WindowState.Minimized)
            _open.WindowState = WindowState.Normal;
        _open.Activate();
        return _open;
    }

    CodeEditorWindow()
    {
        Title = EditorTitle(null);
        Width = 1180;
        Height = 760;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TemplateTheme.ApplyChrome(this);
        AppChrome.ApplyWindowIcon(this);
        PaintCodeText(this);

        ApplyLook(CodeLookStore.For(null));
        PaintCodeText(_edit);
        PaintCodeText(_edit.TextArea);
        PaintCodeText(_edit.TextArea.TextView);
        _edit.ShowLineNumbers = true;
        _edit.LineNumbersForeground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _edit.Options.ConvertTabsToSpaces = true;
        _edit.Options.IndentationSize = 2;
        _edit.Options.EnableHyperlinks = false;
        _edit.Options.EnableEmailHyperlinks = false;
        _edit.Options.HighlightCurrentLine = true;
        _edit.Options.EnableRectangularSelection = true;
        _edit.Options.CutCopyWholeLine = true;
        _edit.Options.AllowScrollBelowDocument = true;
        _multi.Attach(_edit);
        _edit.TextArea.SelectionBrush = TemplateTheme.Brush(Color.FromRgb(0x1E, 0x3A, 0x36));
        _edit.TextArea.TextView.CurrentLineBackground = TemplateTheme.Brush(Color.FromRgb(0x16, 0x1A, 0x20));
        _edit.TextArea.TextView.CurrentLineBorder = new System.Windows.Media.Pen(TemplateTheme.Brush(Color.FromRgb(0x1C, 0x28, 0x2A)), 1);
        _edit.TextArea.Caret.CaretBrush = TemplateTheme.Brush(Color.FromRgb(0xF4, 0xF7, 0xFA));
        _edit.TextArea.TextView.Cursor = EditorCursors.IBeam;
        _edit.TextArea.Cursor = EditorCursors.IBeam;
        _edit.Cursor = EditorCursors.IBeam;
        _edit.TextArea.TextView.ElementGenerators.Add(_glyphs);
        _edit.TextArea.TextView.BackgroundRenderers.Add(_hits);
        _edit.TextArea.TextView.BackgroundRenderers.Add(_marks);
        _edit.TextArea.TextView.BackgroundRenderers.Add(_braces);
        _edit.TextArea.TextView.LineTransformers.Add(_rolePaint);
        _edit.TextArea.TextView.LineTransformers.Add(_yamlPaint);
        _edit.TextArea.Caret.PositionChanged += (_, _) =>
        {
            RefreshStatus();
            _braces.Update(_edit);
            _edit.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        };
        _edit.TextArea.TextView.MouseMove += (_, _) => EditorCursors.KeepMouse(EditorCursors.IBeam);
        _edit.PreviewMouseLeftButtonDown += OnEditClick;
        _plain.PreviewMouseLeftButtonDown += OnPlainClick;
        _edit.TextArea.GotKeyboardFocus += (_, _) => KeepCaret();
        Activated += (_, _) => KeepCaret();
        _edit.TextChanged += (_, _) => OnEdited();
        _edit.TextArea.TextEntering += OnTextEntering;
        _edit.TextArea.TextEntered += OnTextEntered;
        _edit.TextArea.PreviewKeyDown += OnEditorKey;
        _edit.PreviewMouseWheel += OnWheel;
        CompareWindow.HideBars(_edit);
        ApplyScroll();
        BindScrollRail();

        _plain.IsReadOnly = true;
        _plain.AcceptsReturn = true;
        _plain.TextWrapping = TextWrapping.Wrap;
        _plain.Background = _edit.Background;
        _plain.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _plain.BorderThickness = new Thickness(0);
        _plain.FontFamily = _edit.FontFamily;
        PaintCodeText(_plain);
        _plain.FontSize = _font;
        _plain.Padding = new Thickness(14);
        _plain.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _plain.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _plain.Visibility = Visibility.Collapsed;
        CompareWindow.HideBars(_plain);

        _problems.MouseLeftButtonUp += (_, _) => JumpProblem();
        WrapProblems(_problems);
        CompareWindow.HideBars(_problems);

        BuildHintPopup();
        BindAssist();

        _recentList.MaxHeight = 240;
        _recentList.MinWidth = 280;
        _recentList.MouseLeftButtonUp += (_, _) => OpenRecent();
        CompareWindow.HideBars(_recentList);
        _recentPop.Child = _recentList;
        _recentPop.Placement = PlacementMode.Bottom;
        _recentPop.StaysOpen = false;

        _matchCase.Margin = new Thickness(8, 0, 8, 6);
        _whole.Margin = new Thickness(0, 0, 8, 6);
        _regex.Margin = new Thickness(0, 0, 8, 6);
        _inSel.Margin = new Thickness(0, 0, 8, 6);
        _matchCase.Checked += (_, _) => RefreshHits();
        _matchCase.Unchecked += (_, _) => RefreshHits();
        _whole.Checked += (_, _) => RefreshHits();
        _whole.Unchecked += (_, _) => RefreshHits();
        _regex.Checked += (_, _) => RefreshHits();
        _regex.Unchecked += (_, _) => RefreshHits();

        _findBar = BuildFindBar();
        _manyBar = BuildManyBar();
        _gotoBar = BuildGotoBar();
        _findBar.Visibility = Visibility.Collapsed;
        _manyBar.Visibility = Visibility.Collapsed;
        _gotoBar.Visibility = Visibility.Collapsed;

        Content = BuildShell();

        AllowDrop = true;
        Drop += OnDrop;
        DragOver += (_, e) => { e.Effects = System.Windows.DragDropEffects.Copy; e.Handled = true; };
        PreviewKeyDown += OnWindowKey;
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            StopWatch();
            if (ReferenceEquals(_open, this))
                _open = null;
        };
        _check.Tick += (_, _) => { _check.Stop(); ScanCheck(false); };
        _foldWait.Tick += (_, _) => { _foldWait.Stop(); RefreshFolds(); };
        _watchWait.Tick += (_, _) => { _watchWait.Stop(); ReloadFromDisk(); };
        LoadRecent();
        SourceInitialized += (_, _) => PlaceOnUserScreen();
        Loaded += (_, _) =>
        {
            CompareWindow.HideBars(_edit);
            ApplyScroll();
            KeepPaintOrder();
            PlaceOnUserScreen();
            Dispatcher.BeginInvoke(() =>
            {
                if (WindowState != WindowState.Maximized)
                    WindowState = WindowState.Maximized;
            }, DispatcherPriority.ApplicationIdle);
            PulseScrollSoon();
        };
    }

    Border BuildFindBar()
    {
        _find.MinWidth = 180;
        _find.Margin = new Thickness(0, 0, 8, 0);
        _find.VerticalAlignment = VerticalAlignment.Center;
        _find.TextChanged += (_, _) => RefreshHits();
        _replace.MinWidth = 180;
        _replace.Margin = new Thickness(0, 0, 8, 0);
        _replace.VerticalAlignment = VerticalAlignment.Center;
        foreach (var tick in new[] { _matchCase, _whole, _regex, _inSel })
        {
            tick.Margin = new Thickness(0, 0, 10, 0);
            tick.VerticalAlignment = VerticalAlignment.Center;
        }

        var findRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        var findBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        findBtns.Children.Add(TemplateTheme.Pill("Назад", () => FindStep(-1), hint: "Предыдущее совпадение. Shift F3"));
        findBtns.Children.Add(TemplateTheme.Pill("Дальше", () => FindStep(1), hint: "Следующее совпадение. F3"));
        DockPanel.SetDock(findBtns, Dock.Right);
        var findLabel = Label("Найти");
        findLabel.VerticalAlignment = VerticalAlignment.Center;
        findLabel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(findLabel, Dock.Left);
        findRow.Children.Add(findBtns);
        findRow.Children.Add(findLabel);
        findRow.Children.Add(_find);

        _replaceRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        var replaceRow = _replaceRow;
        var replaceBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        replaceBtns.Children.Add(TemplateTheme.Pill("Это", ReplaceOne, hint: "Заменить текущее совпадение"));
        replaceBtns.Children.Add(TemplateTheme.Pill("Все", ReplaceAll, hint: "Заменить все совпадения в файле"));
        replaceBtns.Children.Add(TemplateTheme.Pill("Список", ShowAllHits, hint: "Показать или спрятать все совпадения справа"));
        DockPanel.SetDock(replaceBtns, Dock.Right);
        var replaceLabel = Label("Заменить");
        replaceLabel.VerticalAlignment = VerticalAlignment.Center;
        replaceLabel.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(replaceLabel, Dock.Left);
        replaceRow.Children.Add(replaceBtns);
        replaceRow.Children.Add(replaceLabel);
        replaceRow.Children.Add(_replace);

        var opts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        opts.Children.Add(_matchCase);
        opts.Children.Add(_whole);
        opts.Children.Add(_regex);
        opts.Children.Add(_inSel);

        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(findRow);
        stack.Children.Add(replaceRow);
        stack.Children.Add(opts);
        _replaceRow.Visibility = Visibility.Collapsed;
        return new Border { Child = stack };
    }

    Border BuildManyBar()
    {
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        stack.Children.Add(new TextBlock
        {
            Text = "По одной паре на строку: было => стало. Замены идут сверху вниз.",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            Margin = new Thickness(0, 0, 0, 4)
        });
        _many.Height = 78;
        _many.Margin = new Thickness(0, 0, 0, 4);
        CompareWindow.HideBars(_many);
        stack.Children.Add(_many);
        var row = new WrapPanel();
        row.Children.Add(TemplateTheme.Pill("Заменить все пары", ApplyMany, accent: true));
        stack.Children.Add(row);
        return new Border { Child = stack };
    }

    Border BuildGotoBar()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(Label("Строка"));
        _goto.Width = 90;
        _goto.Margin = new Thickness(0, 0, 6, 6);
        row.Children.Add(_goto);
        row.Children.Add(TemplateTheme.Pill("Перейти", JumpGoto, accent: true));
        return new Border { Child = row };
    }

    DockPanel BuildBottom()
    {
        _status.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _status.FontSize = 12;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextWrapping = TextWrapping.Wrap;
        var dock = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        dock.Children.Add(_status);
        return dock;
    }

    public void OpenPath(string path)
    {
        path = Path.GetFullPath(path);
        var existing = _docs.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            ShowDoc(existing);
            if (!existing.Dirty && !existing.Schematic)
                ReloadFromDisk();
            return;
        }
        if (Directory.Exists(path))
        {
            OpenFolder(path);
            return;
        }
        if (!File.Exists(path))
        {
            CodeAskWindow.Note(this, "Редактор", "Файл не найден.");
            return;
        }
        if (!CodeFiles.CanEdit(path))
        {
            CodeAskWindow.Note(this, "Редактор", "Этот файл не похож на текст, схема тоже не распознана.");
            return;
        }

        var doc = new Doc { Path = path, Lang = CodeFiles.Resolve(path) };
        if (CodeFiles.IsSchematic(path))
        {
            doc.Schematic = true;
            doc.Plain = SchematicInfo.Describe(path);
        }
        else
        {
            try
            {
                CodeText read = CodeCodec.Read(path);
                doc.EncodingName = read.EncodingName;
                doc.Bom = read.Bom;
                doc.NewLine = read.NewLine;
                doc.Document = new TextDocument(read.Text);
                doc.Saved = read.Text;
                doc.PlainOnly = read.Text.Length > CodeCodec.HugeChars;
                doc.Stamp = StampOf(path);
            }
            catch (Exception ex)
            {
                CodeAskWindow.Note(this, "Редактор", "Не открылось: " + CodeSay.File(ex));
                return;
            }
        }
        _docs.Add(doc);
        Remember(path);
        _browseDir = Path.GetDirectoryName(path) ?? _browseDir;
        ShowDoc(doc);
    }

    public void OpenFolder(string dir)
    {
        dir = Path.GetFullPath(dir);
        if (!Directory.Exists(dir))
        {
            CodeAskWindow.Note(this, "Редактор", "Папка не найдена.");
            return;
        }
        _browseDir = dir;
        if (_docs.Count == 0)
        {
            _doc = null;
            Title = EditorTitle(dir);
        }
        _leftOpen = true;
        Slide(_left, _leftWidth);
        ShowLeft("files");
        PaintActs();
        if (_doc == null)
            _status.Text = "Папка открыта. Выберите файл слева, затем правьте и сохраните.";
    }

    void NewDoc()
    {
        var doc = new Doc
        {
            Path = "",
            Lang = "text",
            Document = new TextDocument(""),
            Saved = "",
            EncodingName = "UTF 8",
            NewLine = "\r\n"
        };
        _docs.Add(doc);
        ShowDoc(doc);
    }

    void ShowDoc(Doc doc)
    {
        StoreCurrent();
        _doc = doc;
        _loading = true;
        bool plain = doc.Schematic || doc.PlainOnly;
        _edit.Visibility = plain ? Visibility.Collapsed : Visibility.Visible;
        _plain.Visibility = plain ? Visibility.Visible : Visibility.Collapsed;
        if (plain)
        {
            _plain.Text = doc.Schematic ? doc.Plain : doc.Document?.Text ?? "";
        }
        else if (doc.Document != null)
        {
            _edit.Document = doc.Document;
            _edit.SyntaxHighlighting = PaintDef(doc.Lang);
            _yamlPaint.Lang = doc.Lang;
            _rolePaint.Lang = doc.Lang;
            _rolePaint.Def = _edit.SyntaxHighlighting;
            ApplyLook(CodeLookStore.For(doc.Lang));
            KeepPaintOrder();
            BindFolds();
        }
        _loading = false;
        PaintTabs();
        RefreshHits();
        ScanCheck(false);
        RefreshStatus();
        Watch(doc);
        _multi.Clear();
        RefreshSide();
        Title = EditorTitle(doc.Path);
        if (!plain)
            _edit.Focus();
        RefreshInk();
        if (!plain)
            _edit.TextArea.TextView.Redraw();
        PulseScrollSoon();
    }

    void StoreCurrent()
    {
        if (_doc?.Document != null && !_doc.Schematic && !_doc.PlainOnly)
            _doc.Dirty = _doc.Document.Text != _doc.Saved;
    }

    void OnEdited()
    {
        if (_loading || _doc == null)
            return;
        _doc.Dirty = _edit.Text != _doc.Saved;
        PaintTabs();
        RefreshStatus();
        _check.Stop();
        _check.Start();
        _foldWait.Stop();
        _foldWait.Start();
        RefreshHits();
        RefreshOutline();
        if (_hint.IsOpen)
            ShowHints(false);
        RefreshInk();
        _edit.TextArea.TextView.Redraw();
        QueueMapRebuild();
    }

    void PaintTabs()
    {
        _tabs.Children.Clear();
        foreach (var doc in _docs)
        {
            string name = string.IsNullOrWhiteSpace(doc.Path) ? "Новый файл" : Path.GetFileName(doc.Path);
            if (doc.Dirty)
                name += " *";
            bool on = ReferenceEquals(doc, _doc);
            var chip = new Border
            {
                Background = TemplateTheme.Brush(on ? TemplateTheme.AccentSoft : TemplateTheme.BtnBg),
                BorderBrush = TemplateTheme.Brush(on ? TemplateTheme.AccentText : TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 8, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
                Tag = doc
            };
            var line = new DockPanel();
            var close = new TextBlock
            {
                Text = "\u00D7",
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                Margin = new Thickness(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            close.MouseLeftButtonUp += (_, e) => { e.Handled = true; CloseDoc(doc); };
            DockPanel.SetDock(close, Dock.Right);
            line.Children.Add(close);
            line.Children.Add(new TextBlock
            {
                Text = name,
                Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
                VerticalAlignment = VerticalAlignment.Center
            });
            chip.Child = line;
            BindTabDrag(chip, doc);
            chip.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                ShowDoc(doc);
                chip.ContextMenu = TabMenu(doc);
                chip.ContextMenu.IsOpen = true;
            };
            _tabs.Children.Add(chip);
        }
        _tabs.AllowDrop = true;
        _tabs.DragOver -= OnTabsDragOver;
        _tabs.Drop -= OnTabsDrop;
        _tabs.DragOver += OnTabsDragOver;
        _tabs.Drop += OnTabsDrop;
    }

    void CloseDoc(Doc doc)
    {
        if (doc.Dirty && !AskSave(doc))
            return;
        int at = _docs.IndexOf(doc);
        if (!string.IsNullOrWhiteSpace(doc.Path))
        {
            _closed.Insert(0, doc.Path);
            while (_closed.Count > 16)
                _closed.RemoveAt(_closed.Count - 1);
        }
        _docs.Remove(doc);
        if (_docs.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(_browseDir) && Directory.Exists(_browseDir))
            {
                _doc = null;
                Title = EditorTitle(_browseDir);
                ShowLeft("files");
                _status.Text = "Папка открыта. Выберите файл слева, затем правьте и сохраните.";
                return;
            }
            Close();
            return;
        }
        ShowDoc(_docs[Math.Clamp(at, 0, _docs.Count - 1)]);
    }

    void BindTabDrag(Border chip, Doc doc)
    {
        Point start = default;
        bool armed = false;
        chip.AllowDrop = true;
        chip.Cursor = Cursors.Hand;
        chip.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is TextBlock mark && mark.Text == "\u00D7")
                return;
            start = e.GetPosition(chip);
            armed = true;
        };
        chip.PreviewMouseMove += (_, e) =>
        {
            if (!armed || e.LeftButton != MouseButtonState.Pressed)
                return;
            Point now = e.GetPosition(chip);
            if (Math.Abs(now.X - start.X) < 6 && Math.Abs(now.Y - start.Y) < 6)
                return;
            armed = false;
            chip.Opacity = 0.55;
            try { DragDrop.DoDragDrop(chip, doc, System.Windows.DragDropEffects.Move); }
            finally { chip.Opacity = 1; PaintTabs(); }
        };
        chip.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!armed)
                return;
            armed = false;
            if (e.OriginalSource is TextBlock mark && mark.Text == "\u00D7")
                return;
            ShowDoc(doc);
        };
        chip.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(Doc)) ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
            e.Handled = true;
            chip.BorderBrush = TemplateTheme.Brush(TemplateTheme.AccentText);
        };
        chip.DragLeave += (_, _) => PaintTabs();
        chip.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(typeof(Doc)) is Doc moving)
                MoveTab(moving, doc, e.GetPosition(chip).X > chip.ActualWidth / 2);
        };
    }

    void OnTabsDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(Doc)) ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    void OnTabsDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(Doc)) is not Doc moving || _docs.Count == 0)
            return;
        MoveTab(moving, _docs[^1], true);
        e.Handled = true;
    }

    void MoveTab(Doc moving, Doc target, bool after)
    {
        int from = _docs.IndexOf(moving);
        int to = _docs.IndexOf(target);
        if (from < 0 || to < 0 || ReferenceEquals(moving, target))
        {
            PaintTabs();
            return;
        }
        _docs.RemoveAt(from);
        if (from < to)
            to--;
        if (after)
            to++;
        to = Math.Clamp(to, 0, _docs.Count);
        _docs.Insert(to, moving);
        PaintTabs();
    }

    bool AskSave(Doc doc)
    {
        string name = string.IsNullOrWhiteSpace(doc.Path) ? "Новый файл" : Path.GetFileName(doc.Path);
        var answer = CodeAskWindow.AskSave(this, name);
        KeepCaret();
        _edit.Focus();
        if (answer == MessageBoxResult.Cancel)
            return false;
        if (answer == MessageBoxResult.Yes)
        {
            ShowDoc(doc);
            return Save(false);
        }
        return true;
    }

    bool Save(bool saveAs)
    {
        if (_doc == null || _doc.Schematic)
            return false;
        string path = _doc.Path;
        if (saveAs || string.IsNullOrWhiteSpace(path))
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                FileName = string.IsNullOrWhiteSpace(path) ? "file.txt" : Path.GetFileName(path),
                Filter = "Текст, код и скрипты|*.yml;*.yaml;*.json;*.xml;*.md;*.kts;*.properties;*.bat;*.cmd;*.ps1;*.py;*.js;*.vbs;*.txt|Все файлы|*.*"
            };
            if (dlg.ShowDialog(this) != true)
                return false;
            path = dlg.FileName;
        }
        try
        {
            string text = _doc.PlainOnly ? _plain.Text : _edit.Text;
            string disk = CodeCodec.ApplyNewLine(text, _doc.NewLine);
            CodeCodec.Write(path, disk, _doc.EncodingName, _doc.Bom);
            _doc.Path = path;
            _doc.Lang = CodeFiles.Resolve(path);
            _doc.Saved = text.Replace("\r\n", "\n");
            _doc.Dirty = false;
            _doc.Stamp = StampOf(path);
            if (!_doc.PlainOnly)
            {
                _edit.SyntaxHighlighting = PaintDef(_doc.Lang);
                _yamlPaint.Lang = _doc.Lang;
                _rolePaint.Lang = _doc.Lang;
                _rolePaint.Def = _edit.SyntaxHighlighting;
                ApplyLook(CodeLookStore.For(_doc.Lang));
                KeepPaintOrder();
                BindFolds();
            }
            Remember(path);
            PaintTabs();
            RefreshStatus();
            Watch(_doc);
            KeepCaret();
            _edit.Focus();
            return true;
        }
        catch (Exception ex)
        {
            CodeAskWindow.Note(this, "Редактор", "Не сохранилось: " + CodeSay.File(ex));
            KeepCaret();
            return false;
        }
    }

    void SaveAll()
    {
        StoreCurrent();
        var dirty = _docs.Where(d => d.Dirty && !d.Schematic).ToList();
        if (dirty.Count == 0)
        {
            _status.Text = "Несохранённых правок нет.";
            return;
        }
        foreach (var doc in dirty)
        {
            ShowDoc(doc);
            if (!Save(false))
                return;
        }
        _status.Text = "Сохранено файлов: " + dirty.Count;
        KeepCaret();
    }

    void ReloadNow()
    {
        if (_doc == null || string.IsNullOrWhiteSpace(_doc.Path) || _doc.Schematic)
            return;
        if (_doc.Dirty)
        {
            var answer = CodeAskWindow.AskSave(this, Path.GetFileName(_doc.Path));
            if (answer == MessageBoxResult.Cancel)
                return;
            if (answer == MessageBoxResult.Yes && !Save(false))
                return;
            if (answer == MessageBoxResult.No)
                _doc.Dirty = false;
        }
        _doc.Stamp = "";
        ReloadFromDisk();
        KeepCaret();
        _edit.Focus();
    }

    void SetEncoding(string name)
    {
        if (_doc == null || _doc.Schematic)
            return;
        _doc.EncodingName = name;
        _doc.Dirty = true;
        PaintTabs();
        RefreshStatus();
        _status.Text = "При сохранении будет " + name + ".";
    }

    void SetNewLine(string nl)
    {
        if (_doc == null || _doc.Schematic)
            return;
        _doc.NewLine = nl;
        _doc.Dirty = true;
        PaintTabs();
        RefreshStatus();
        _status.Text = nl == "\n" ? "При сохранении будут переводы строк LF." : "При сохранении будут переводы строк CRLF.";
    }

    void OpenDialog()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = "Текст, код, скрипты и схемы|*.yml;*.yaml;*.json;*.xml;*.md;*.kts;*.properties;*.bat;*.cmd;*.ps1;*.py;*.js;*.vbs;*.schem;*.litematic;*.txt|Все файлы|*.*"
        };
        if (dlg.ShowDialog(this) != true)
            return;
        foreach (string path in dlg.FileNames)
            OpenPath(path);
    }

    void OnDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            return;
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files)
            return;
        foreach (string file in files)
        {
            if (Directory.Exists(file))
            {
                OpenFolder(file);
                continue;
            }
            OpenPath(file);
        }
    }

    void ShowFind(bool replace)
    {
        bool open = _findBar.Visibility == Visibility.Visible;
        bool replaceOn = open && _replaceRow.Visibility == Visibility.Visible;
        if (open && replace == replaceOn)
        {
            HideFind();
            return;
        }

        _findBar.Visibility = Visibility.Visible;
        _replaceRow.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        _find.Focus();
        _find.SelectAll();
        if (_edit.SelectionLength > 0 && _doc is { Schematic: false })
            _find.Text = _edit.SelectedText;
        RefreshHits();
        PaintTools();
    }

    void HideFind()
    {
        _findBar.Visibility = Visibility.Collapsed;
        _replaceRow.Visibility = Visibility.Collapsed;
        _hits.Clear();
        _edit.TextArea.TextView.Redraw();
        RefreshStatus();
        PaintTools();
        KeepCaret();
        _edit.Focus();
    }

    void ToggleMany()
    {
        _manyBar.Visibility = _manyBar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (_manyBar.Visibility == Visibility.Visible)
            _many.Focus();
    }

    void ShowGoto()
    {
        if (_gotoBar.Visibility == Visibility.Visible)
        {
            _gotoBar.Visibility = Visibility.Collapsed;
            _edit.Focus();
            return;
        }

        _gotoBar.Visibility = Visibility.Visible;
        _goto.Text = _edit.TextArea.Caret.Line.ToString();
        _goto.Focus();
        _goto.SelectAll();
    }

    void JumpGoto()
    {
        if (_doc == null || _doc.Schematic)
            return;
        if (!int.TryParse(_goto.Text.Trim(), out int line))
            return;
        line = Math.Clamp(line, 1, Math.Max(1, _edit.Document.LineCount));
        _edit.CaretOffset = _edit.Document.GetLineByNumber(line).Offset;
        _edit.ScrollTo(line, 0);
        _edit.Focus();
        _gotoBar.Visibility = Visibility.Collapsed;
    }

    void ShowRecent()
    {
        _recentList.ItemsSource = _recent.Where(File.Exists).Select(Path.GetFileName).ToList();
        _recentList.Tag = _recent.Where(File.Exists).ToList();
        _recentPop.PlacementTarget = this;
        _recentPop.HorizontalOffset = 18;
        _recentPop.VerticalOffset = 78;
        _recentPop.IsOpen = _recent.Count > 0;
        if (_recent.Count == 0)
            _status.Text = "Недавних файлов пока нет.";
    }

    void OpenRecent()
    {
        if (_recentList.SelectedIndex < 0 || _recentList.Tag is not List<string> paths)
            return;
        if (_recentList.SelectedIndex >= paths.Count)
            return;
        _recentPop.IsOpen = false;
        OpenPath(paths[_recentList.SelectedIndex]);
    }

    void RefreshHits()
    {
        _hits.Clear();
        if (_doc == null || _doc.Schematic || _findBar.Visibility != Visibility.Visible)
        {
            _edit.TextArea.TextView.Redraw();
            RefreshStatus();
            return;
        }
        try
        {
            foreach (var hit in Hits())
                _hits.Add(hit.At, hit.Len);
            _status.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        }
        catch (Exception ex)
        {
            _status.Text = "Выражение: " + CodeSay.From(ex);
            _status.Foreground = TemplateTheme.Brush(TemplateTheme.Danger);
        }
        _edit.TextArea.TextView.Redraw();
        RefreshStatus();
    }

    List<CodeHit> Hits()
    {
        var all = CodeCheck.FindHits(_edit.Text, _find.Text, _matchCase.IsChecked == true, _whole.IsChecked == true, _regex.IsChecked == true);
        if (_inSel.IsChecked != true || _edit.SelectionLength == 0)
            return all;
        int a = _edit.SelectionStart;
        int b = a + _edit.SelectionLength;
        return all.Where(h => h.At >= a && h.At + h.Len <= b).ToList();
    }

    void FindStep(int dir)
    {
        List<CodeHit> hits;
        try { hits = Hits(); }
        catch (Exception ex)
        {
            _status.Text = "Выражение: " + CodeSay.From(ex);
            return;
        }
        if (hits.Count == 0)
            return;
        int caret = _edit.CaretOffset;
        CodeHit pick;
        if (dir > 0)
        {
            pick = hits.FirstOrDefault(h => h.At >= caret + (_findAt == caret ? 1 : 0));
            if (pick.Len == 0 && !hits.Any(h => h.At == pick.At && h.Len == pick.Len))
                pick = hits[0];
            if (!hits.Contains(pick))
                pick = hits[0];
        }
        else
        {
            pick = hits.LastOrDefault(h => h.At < caret);
            if (pick.Len == 0 && !hits.Any(h => h.At == pick.At))
                pick = hits[^1];
            if (!hits.Contains(pick) && pick.At == 0 && pick.Len == 0)
                pick = hits[^1];
        }
        _findAt = pick.At;
        _edit.Select(pick.At, pick.Len);
        _edit.ScrollTo(_edit.Document.GetLineByOffset(pick.At).LineNumber, 0);
        RefreshStatus();
    }

    void ReplaceOne()
    {
        if (_doc == null || _doc.Schematic)
            return;
        if (_edit.SelectionLength > 0)
        {
            try
            {
                var hits = Hits();
                if (hits.Any(h => h.At == _edit.SelectionStart && h.Len == _edit.SelectionLength))
                {
                    string insert = _replace.Text;
                    if (_regex.IsChecked == true)
                    {
                        var opt = RegexOptions.CultureInvariant;
                        if (_matchCase.IsChecked != true)
                            opt |= RegexOptions.IgnoreCase;
                        insert = Regex.Replace(_edit.SelectedText, _find.Text, _replace.Text ?? "", opt, TimeSpan.FromMilliseconds(250));
                    }
                    _edit.SelectedText = insert;
                    FindStep(1);
                    return;
                }
            }
            catch (Exception ex)
            {
                _status.Text = "Выражение: " + CodeSay.From(ex);
                return;
            }
        }
        FindStep(1);
    }

    void ReplaceAll()
    {
        if (string.IsNullOrEmpty(_find.Text) || _doc == null || _doc.Schematic)
            return;
        try
        {
            string next = CodeCheck.ReplaceHits(_edit.Text, _find.Text, _replace.Text, _matchCase.IsChecked == true, _whole.IsChecked == true, _regex.IsChecked == true, out int hits);
            if (hits == 0)
            {
                _status.Text = "Совпадений нет.";
                return;
            }
            _edit.Document.Text = next;
            _status.Text = "Заменено: " + hits;
        }
        catch (Exception ex)
        {
            _status.Text = "Выражение: " + CodeSay.From(ex);
        }
    }

    void ApplyMany()
    {
        if (_doc == null || _doc.Schematic)
            return;
        var pairs = new List<(string From, string To)>();
        foreach (string raw in _many.Text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0)
                continue;
            int cut = line.IndexOf("=>", StringComparison.Ordinal);
            if (cut <= 0)
                continue;
            pairs.Add((line[..cut].Trim(), line[(cut + 2)..].Trim()));
        }
        if (pairs.Count == 0)
        {
            CodeAskWindow.Note(this, "Редактор", "Нужна хотя бы одна строка вида было => стало.");
            return;
        }
        string next = CodeCheck.ReplaceMany(_edit.Text, pairs, _matchCase.IsChecked == true, out int hits);
        _edit.Document.Text = next;
        _status.Text = "Замен: " + hits;
    }

    void RunCheck() => ScanCheck(true);

    void ScanCheck(bool loud)
    {
        _marks.Clear();
        _problems.Items.Clear();
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
        {
            _problems.Visibility = Visibility.Collapsed;
            RefreshStatus();
            if (loud)
                ShowToast("Этот файл проверять не нужно.");
            return;
        }
        IReadOnlyList<CodeIssue> issues = CodeCheck.Inspect(_edit.Text, _doc.Lang);
        if (!loud)
        {
            int caret = _edit.TextArea.Caret.Line;
            issues = issues.Where(issue => issue.Line != caret || !CodeCheck.IsOpenSetting(issue)).ToList();
        }
        foreach (var issue in issues)
        {
            _marks.Add(issue);
            _problems.Items.Add("Строка " + issue.Line + ", столбец " + issue.Column + ": " + issue.Message);
        }
        _problems.Tag = issues;
        _problems.Visibility = Visibility.Visible;
        _edit.TextArea.TextView.Redraw();
        RefreshSide();
        RefreshStatus();
        if (!loud)
            return;
        if (issues.Count == 0)
            ShowToast("Ошибок нет.");
        else
        {
            ShowToast("Найдено ошибок: " + issues.Count + ". F8 ведёт к следующей.");
            _rightOpen = true;
            Slide(_right, RightPane);
            ShowRight("problems");
        }
    }

    void JumpProblem()
    {
        if (_problems.SelectedIndex < 0 || _problems.Tag is not IReadOnlyList<CodeIssue> issues)
            return;
        if (_problems.SelectedIndex >= issues.Count)
            return;
        var issue = issues[_problems.SelectedIndex];
        var line = _edit.Document.GetLineByNumber(Math.Clamp(issue.Line, 1, _edit.Document.LineCount));
        int offset = Math.Min(line.EndOffset, line.Offset + Math.Max(0, issue.Column - 1));
        _edit.CaretOffset = offset;
        _edit.ScrollTo(issue.Line, issue.Column);
        _edit.Focus();
    }

    void JumpIssue(int dir)
    {
        if (_problems.Tag is not IReadOnlyList<CodeIssue> issues || issues.Count == 0)
        {
            _status.Text = "Ошибок нет.";
            return;
        }
        int line = _edit.TextArea.Caret.Line;
        int col = _edit.TextArea.Caret.Column;
        CodeIssue pick = issues[0];
        bool found = false;
        if (dir > 0)
        {
            foreach (var issue in issues)
            {
                if (issue.Line > line || (issue.Line == line && issue.Column > col))
                {
                    pick = issue;
                    found = true;
                    break;
                }
            }
            if (!found)
                pick = issues[0];
        }
        else
        {
            pick = issues[^1];
            for (int i = issues.Count - 1; i >= 0; i--)
            {
                var issue = issues[i];
                if (issue.Line < line || (issue.Line == line && issue.Column < col))
                {
                    pick = issue;
                    break;
                }
            }
        }
        int index = 0;
        for (int i = 0; i < issues.Count; i++)
        {
            if (issues[i].Line == pick.Line && issues[i].Column == pick.Column && issues[i].Message == pick.Message)
            {
                index = i;
                break;
            }
        }
        _problems.SelectedIndex = index;
        JumpProblem();
        _rightOpen = true;
        Slide(_right, RightPane);
        ShowRight("problems");
    }

    void FormatDoc()
    {
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
        {
            ShowToast("Этот файл нельзя выровнять.");
            return;
        }
        try
        {
            if (_doc.Lang == "json")
            {
                using var parsed = JsonDocument.Parse(_edit.Text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                _edit.Document.Text = JsonSerializer.Serialize(parsed.RootElement, _jsonPretty).Replace("\r\n", "\n");
            }
            else if (_doc.Lang == "xml")
            {
                var xml = XDocument.Parse(_edit.Text);
                _edit.Document.Text = xml.ToString().Replace("\r\n", "\n");
            }
            else if (_doc.Lang == "yaml")
            {
                _edit.Document.Text = CodeCheck.PrettyYaml(_edit.Text);
            }
            else
            {
                ShowToast("Выровнять можно JSON, YAML и XML.");
                return;
            }
            ShowToast("Текст выровнен.");
        }
        catch (Exception ex)
        {
            CodeAskWindow.Note(this, "Редактор", "Сначала исправьте ошибки. " + CodeSay.From(ex));
        }
    }

    void ToggleWrap()
    {
        _wrap = !_wrap;
        SaveLookField(look => look.Wrap = _wrap);
        ApplyScroll();
        _status.Text = _wrap ? "Перенос строк включён." : "Перенос строк выключен.";
        PulseScrollSoon();
    }

    void SaveLookField(Action<CodeLook> edit)
    {
        var book = CodeLookStore.Book;
        CodeLook look = book.Common;
        if (_doc != null && book.ByLang.TryGetValue(_doc.Lang, out var extra))
            look = extra;
        edit(look);
        CodeLookStore.Save(book);
    }

    void ApplyLook(CodeLook look)
    {
        _wrap = look.Wrap;
        _font = look.Size;
        try
        {
            _edit.FontFamily = string.Equals(look.Font, "Cascadia Mono", StringComparison.OrdinalIgnoreCase)
                ? CodeFont
                : new FontFamily(look.Font + ", Cascadia Mono, Consolas");
        }
        catch
        {
            _edit.FontFamily = CodeFont;
        }

        _edit.FontSize = _font;
        _plain.FontFamily = _edit.FontFamily;
        _plain.FontSize = _font;
        _edit.Background = CodeLookStore.BackBrush(look);
        _plain.Background = _edit.Background;
        _edit.Foreground = CodeLookStore.TextBrush(look);
        _plain.Foreground = _edit.Foreground;
        ApplyScroll();
    }

    static ICSharpCode.AvalonEdit.Highlighting.IHighlightingDefinition? PaintDef(string lang) =>
        string.Equals(lang, "yaml", StringComparison.OrdinalIgnoreCase) ? null : CodeHighlight.For(lang);

    void ApplyScroll()
    {
        _edit.WordWrap = _wrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(_edit, _wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden);
        ScrollViewer.SetVerticalScrollBarVisibility(_edit, ScrollBarVisibility.Hidden);
    }

    void ShowLook()
    {
        var win = new CodeLookWindow(_doc?.Lang ?? "text", () =>
        {
            if (_doc != null)
            {
                _edit.SyntaxHighlighting = PaintDef(_doc.Lang);
                _yamlPaint.Lang = _doc.Lang;
                _rolePaint.Lang = _doc.Lang;
                _rolePaint.Def = _edit.SyntaxHighlighting;
                ApplyLook(CodeLookStore.For(_doc.Lang));
                KeepPaintOrder();
                RefreshInk();
            }
            else
                ApplyLook(CodeLookStore.For(null));
            _edit.TextArea.TextView.Redraw();
        })
        {
            Owner = this
        };
        win.Show();
    }

    void OfferOpen()
    {
        if (_doc != null && File.Exists(_doc.Path))
            CodeOpen.OfferDefault(_doc.Path);
    }

    void OnTextEntering(object sender, TextCompositionEventArgs e)
    {
        if (_doc == null || _doc.Schematic || e.Text.Length != 1 || _multi.Active)
            return;
        if (TryTypePair(e.Text[0]))
            e.Handled = true;
    }

    void OnTextEntered(object sender, TextCompositionEventArgs e)
    {
        if (_doc == null || _doc.Schematic || e.Text.Length == 0 || _multi.Active)
            return;
        char c = e.Text[0];
        if (!char.IsLetterOrDigit(c) && c != '_')
        {
            if (c is not ('"' or '\'' or '(' or '[' or '{'))
                _hint.IsOpen = false;
            return;
        }
        ShowHints(false);
    }

    /// <summary>Пара скобок и кавычек: курсор внутри, лишнюю закрывающую не дублируем.</summary>
    bool TryTypePair(char c)
    {
        var doc = _edit.Document;
        int caret = _edit.CaretOffset;
        int selStart = _edit.SelectionStart;
        int selLen = _edit.SelectionLength;

        if (selLen == 0 && IsCloser(c) && caret < doc.TextLength && doc.GetCharAt(caret) == c)
        {
            _edit.CaretOffset = caret + 1;
            return true;
        }

        char close = CloserOf(c);
        if (close == '\0')
            return false;

        if (selLen > 0)
        {
            string inner = doc.GetText(selStart, selLen);
            doc.Replace(selStart, selLen, c + inner + close);
            _edit.Select(selStart + 1, selLen);
            return true;
        }

        if ((c == '"' || c == '\'') && InsideOpenQuote(c, caret))
        {
            doc.Insert(caret, c.ToString());
            _edit.CaretOffset = caret + 1;
            return true;
        }

        if (!ShouldOpenPair(c, caret))
            return false;

        doc.Insert(caret, string.Concat(c, close));
        _edit.CaretOffset = caret + 1;
        return true;
    }

    bool InsideOpenQuote(char quote, int caret)
    {
        var doc = _edit.Document;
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
        var doc = _edit.Document;
        bool quote = open is '"' or '\'';
        if (open == '\'')
        {
            // Апостроф внутри слова не открывает пару кавычек.
            if (caret > 0 && IsWordChar(doc.GetCharAt(caret - 1)))
                return false;
        }

        if (quote && caret < doc.TextLength)
        {
            char next = doc.GetCharAt(caret);
            // Перед буквой или уже стоящей такой же кавычкой вторую пару не ставим.
            if (IsWordChar(next) || next == open)
                return false;
        }

        return true;
    }

    bool TryDeleteEmptyPair()
    {
        if (_doc == null || _doc.Schematic || _multi.Active || _edit.SelectionLength > 0)
            return false;
        int caret = _edit.CaretOffset;
        var doc = _edit.Document;
        if (caret <= 0 || caret >= doc.TextLength)
            return false;
        char open = doc.GetCharAt(caret - 1);
        char close = CloserOf(open);
        if (close == '\0' || doc.GetCharAt(caret) != close)
            return false;
        doc.Remove(caret - 1, 2);
        _edit.CaretOffset = caret - 1;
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

    void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (_hint.IsOpen)
        {
            if (e.Key == Key.Down) { MoveHint(1); e.Handled = true; return; }
            if (e.Key == Key.Up) { MoveHint(-1); e.Handled = true; return; }
            if (e.Key is Key.Enter or Key.Tab) { AcceptHint(); e.Handled = true; return; }
            if (e.Key == Key.Escape) { _hint.IsOpen = false; e.Handled = true; return; }
        }
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ShowHints(true);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back && Keyboard.Modifiers == ModifierKeys.None && TryDeleteEmptyPair())
            e.Handled = true;
    }

    void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { RedoEdit(); e.Handled = true; }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) { RedoEdit(); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { UndoEdit(); e.Handled = true; }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save(false); e.Handled = true; }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { Save(true); e.Handled = true; }
        else if (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)) { SaveAll(); e.Handled = true; }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) { OpenDialog(); e.Handled = true; }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { NewDoc(); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { ShowFind(false); e.Handled = true; }
        else if (e.Key == Key.H && Keyboard.Modifiers == ModifierKeys.Control) { ShowFind(true); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { ToggleMany(); e.Handled = true; }
        else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control) { ShowGoto(); e.Handled = true; }
        else if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control && _doc != null) { CloseDoc(_doc); e.Handled = true; }
        else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { DuplicateLine(); e.Handled = true; }
        else if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { _hint.IsOpen = false; _multi.AddNextOccurrence(); RefreshStatus(); e.Handled = true; }
        else if (e.Key == Key.L && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { _multi.SelectAllOccurrences(); RefreshStatus(); e.Handled = true; }
        else if (e.Key == Key.P && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { ShowPalette(); e.Handled = true; }
        else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control) { ToggleLeft(); e.Handled = true; }
        else if (e.Key == Key.J && Keyboard.Modifiers == ModifierKeys.Control) { ToggleRight(); e.Handled = true; }
        else if (e.Key == Key.B && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { ToggleBars(); e.Handled = true; }
        else if (e.Key == Key.F11) { ToggleZen(); e.Handled = true; }
        else if (e.Key == Key.F1) { ShowHelp(); e.Handled = true; }
        else if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.Control) { ToggleBookmark(); e.Handled = true; }
        else if (e.Key == Key.F2) { JumpBookmark(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; }
        else if (e.Key == Key.Up && (Keyboard.Modifiers == ModifierKeys.Alt || Keyboard.Modifiers == ModifierKeys.Control)) { MoveLine(-1); e.Handled = true; }
        else if (e.Key == Key.Down && (Keyboard.Modifiers == ModifierKeys.Alt || Keyboard.Modifiers == ModifierKeys.Control)) { MoveLine(1); e.Handled = true; }
        else if (e.Key == Key.Up && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)) { _multi.AddVertical(-1); RefreshStatus(); e.Handled = true; }
        else if (e.Key == Key.Down && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Alt)) { _multi.AddVertical(1); RefreshStatus(); e.Handled = true; }
        else if (e.Key == Key.OemCloseBrackets && Keyboard.Modifiers == ModifierKeys.Control) { JumpBracket(); e.Handled = true; }
        else if (e.Key == Key.OemQuestion && Keyboard.Modifiers == ModifierKeys.Control) { ToggleComment(); e.Handled = true; }
        else if (e.Key == Key.Oem2 && Keyboard.Modifiers == ModifierKeys.Control) { ToggleComment(); e.Handled = true; }
        else if (e.Key == Key.F3) { FindStep(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; }
        else if (e.Key == Key.F8) { JumpIssue(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; }
        else if (e.Key == Key.F5) { ReloadNow(); e.Handled = true; }
        else if (e.Key == Key.F9) { RunScript(Keyboard.Modifiers == ModifierKeys.Shift); e.Handled = true; }
        else if (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.None) { OpenHere(); e.Handled = true; }
        else if (e.Key == Key.Enter && _goto.IsKeyboardFocusWithin) { JumpGoto(); e.Handled = true; }
        else if (e.Key == Key.Escape)
        {
            if (_hint.IsOpen) { _hint.IsOpen = false; e.Handled = true; }
            else if (_assist.Visibility == Visibility.Visible) { HideAssist(); e.Handled = true; }
            else if (_findBar.Visibility == Visibility.Visible) { HideFind(); e.Handled = true; }
            else if (_gotoBar.Visibility == Visibility.Visible) { _gotoBar.Visibility = Visibility.Collapsed; e.Handled = true; }
            else if (_manyBar.Visibility == Visibility.Visible) { _manyBar.Visibility = Visibility.Collapsed; e.Handled = true; }
            else if (_palette.Visibility == Visibility.Visible) { _palette.Visibility = Visibility.Collapsed; PaintTools(); e.Handled = true; }
            else if (_help.Visibility == Visibility.Visible) { _help.Visibility = Visibility.Collapsed; e.Handled = true; }
            else if (_multi.Active) { _multi.Clear(); RefreshStatus(); e.Handled = true; }
            else if (_zen) { ToggleZen(); e.Handled = true; }
        }
        else if (e.Key == Key.Enter && _find.IsKeyboardFocusWithin)
        {
            FindStep(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add && Keyboard.Modifiers == ModifierKeys.Control) { Zoom(1); e.Handled = true; }
        else if (e.Key is Key.OemMinus or Key.Subtract && Keyboard.Modifiers == ModifierKeys.Control) { Zoom(-1); e.Handled = true; }
        else if (e.Key is Key.D0 or Key.NumPad0 && Keyboard.Modifiers == ModifierKeys.Control) { Zoom(0); e.Handled = true; }
    }

    void DuplicateLine()
    {
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
            return;

        var doc = _edit.Document;
        if (_edit.SelectionLength > 0)
        {
            int start = _edit.SelectionStart;
            int len = _edit.SelectionLength;
            string copy = doc.GetText(start, len);
            doc.Insert(start + len, copy);
            _edit.Select(start + len, len);
            return;
        }

        int lineNo = _edit.TextArea.Caret.Line;
        int column = _edit.TextArea.Caret.Column;
        var line = doc.GetLineByNumber(lineNo);
        string text = doc.GetText(line);
        doc.Insert(line.EndOffset, "\n" + text);
        var copyLine = doc.GetLineByNumber(lineNo + 1);
        int offset = Math.Min(copyLine.Offset + Math.Max(0, column - 1), copyLine.EndOffset);
        _edit.CaretOffset = offset;
        _edit.TextArea.Caret.BringCaretToView();
    }

    void ToggleComment()
    {
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
            return;
        string mark = CodeFiles.CommentOf(_doc.Lang);
        if (mark.Length == 0)
        {
            _status.Text = "Для этого языка комментарий строки не задан.";
            return;
        }
        var line = _edit.Document.GetLineByNumber(_edit.TextArea.Caret.Line);
        string text = _edit.Document.GetText(line);
        string trim = text.TrimStart();
        int pad = text.Length - trim.Length;
        if (trim.StartsWith(mark.TrimEnd(), StringComparison.Ordinal))
        {
            int cut = text.IndexOf(mark.TrimEnd(), StringComparison.Ordinal);
            int skip = mark.TrimEnd().Length;
            if (cut + skip < text.Length && text[cut + skip] == ' ')
                skip++;
            _edit.Document.Replace(line.Offset + cut, skip, "");
        }
        else
        {
            _edit.Document.Insert(line.Offset + pad, mark);
        }
    }

    internal static void PaintCodeText(DependencyObject target)
    {
        TextOptions.SetTextFormattingMode(target, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(target, TextRenderingMode.ClearType);
    }

    static string EditorTitle(string? path)
    {
        string title = "Zwmenu: редактор  " + Zwmenu.Services.AppUpdate.Current;
        if (!string.IsNullOrWhiteSpace(path))
            title += "  " + Path.GetFileName(path);
        return title;
    }

    static FontFamily LoadCodeFont()
    {
        try
        {
            EnsureCodeFontFiles();
        }
        catch
        {
        }

        foreach (var family in CodeFontCandidates())
        {
            if (IsBundledCascadia(family))
                return family;
        }

        return new FontFamily("Courier New, Lucida Console, Segoe UI Symbol, Segoe UI");
    }

    const string CodeFontChain = "./#Cascadia Mono, ./#Noto Sans Symbols 2, Segoe UI Symbol, Segoe UI, Segoe UI Emoji, Arial";

    static IEnumerable<FontFamily> CodeFontCandidates()
    {
        foreach (string folder in CodeFontFolders())
        {
            if (!Directory.Exists(folder))
                continue;
            string dir = folder;
            if (!dir.EndsWith(Path.DirectorySeparatorChar))
                dir += Path.DirectorySeparatorChar;
            FontFamily? file = null;
            try
            {
                file = new FontFamily(new Uri(dir, UriKind.Absolute), CodeFontChain);
            }
            catch
            {
            }

            if (file != null)
                yield return file;
        }

        foreach (string root in new[]
        {
            "pack://application:,,,/Fonts/",
            "pack://application:,,,/fonts/",
            "pack://application:,,,/Zwmenu;component/Fonts/",
            "pack://application:,,,/Zwmenu;component/fonts/"
        })
        {
            FontFamily? pack = null;
            try
            {
                pack = new FontFamily(new Uri(root), CodeFontChain);
            }
            catch
            {
            }

            if (pack != null)
                yield return pack;
        }
    }

    static IEnumerable<string> CodeFontFolders()
    {
        yield return Path.Combine(AppContext.BaseDirectory, "Fonts");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "Fonts");
    }

    static bool IsBundledCascadia(FontFamily family)
    {
        try
        {
            foreach (var face in family.GetTypefaces())
            {
                if (!face.TryGetGlyphTypeface(out var glyphs))
                    continue;
                string names = string.Join(" ", glyphs.FamilyNames.Values);
                if (names.IndexOf("Cascadia", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                string uri = glyphs.FontUri?.OriginalString ?? "";
                if (uri.IndexOf("cascadia", StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (glyphs.CharacterToGlyphMap.ContainsKey(0x2116) && glyphs.CharacterToGlyphMap.ContainsKey(0x0416))
                    return true;
            }
        }
        catch
        {
        }

        return false;
    }

    static void EnsureCodeFontFiles()
    {
        foreach (string dir in CodeFontFolders())
        {
            try
            {
                Directory.CreateDirectory(dir);
                ExtractCodeFont("CascadiaMono-Regular.ttf", dir);
                ExtractCodeFont("CascadiaMono-Bold.ttf", dir);
                ExtractCodeFont("NotoSansSymbols2-Regular.ttf", dir);
                if (FontReady(dir))
                    return;
            }
            catch
            {
            }
        }
    }

    static bool FontReady(string dir)
    {
        string regular = Path.Combine(dir, "CascadiaMono-Regular.ttf");
        string bold = Path.Combine(dir, "CascadiaMono-Bold.ttf");
        string symbols = Path.Combine(dir, "NotoSansSymbols2-Regular.ttf");
        return File.Exists(regular) && new FileInfo(regular).Length > 10000
            && File.Exists(bold) && new FileInfo(bold).Length > 10000
            && File.Exists(symbols) && new FileInfo(symbols).Length > 10000;
    }

    static void ExtractCodeFont(string fileName, string dir)
    {
        string dest = Path.Combine(dir, fileName);
        if (File.Exists(dest) && new FileInfo(dest).Length > 10000)
            return;
        if (Application.Current == null)
            return;

        string leaf = fileName.ToLowerInvariant();
        foreach (string uriText in new[]
        {
            "pack://application:,,,/fonts/" + leaf,
            "pack://application:,,,/Zwmenu;component/fonts/" + leaf
        })
        {
            try
            {
                var info = Application.GetResourceStream(new Uri(uriText));
                if (info?.Stream == null)
                    continue;
                using (info.Stream)
                using (var output = File.Create(dest))
                    info.Stream.CopyTo(output);
                if (File.Exists(dest) && new FileInfo(dest).Length > 10000)
                    return;
            }
            catch
            {
            }
        }
    }

    void Zoom(int dir)
    {
        _font = dir == 0 ? 14 : Math.Clamp(_font + dir, 10, 36);
        _edit.FontSize = _font;
        _plain.FontSize = _font;
        SaveLookField(look => look.Size = _font);
        PulseScrollSoon();
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            Zoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (!_wrap && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            _edit.ScrollToHorizontalOffset(Math.Max(0, _edit.HorizontalOffset - e.Delta));
            e.Handled = true;
            return;
        }

        SmoothWheel(e.Delta);
        e.Handled = true;
    }

    void BuildHintPopup()
    {
        _hintList.MaxHeight = 196;
        _hintList.MinWidth = 240;
        _hintList.BorderThickness = new Thickness(0);
        _hintList.Background = Brushes.Transparent;
        _hintList.Padding = new Thickness(0);
        _hintList.Focusable = false;
        _hintList.MouseLeftButtonUp += (_, _) => AcceptHint();
        _hintList.MouseMove += HintHover;
        CompareWindow.HideBars(_hintList);
        StyleHintList();

        _hintHead.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _hintHead.FontSize = 11;
        _hintHead.Margin = new Thickness(10, 8, 10, 4);
        _hintFoot.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _hintFoot.FontSize = 11;
        _hintFoot.Margin = new Thickness(10, 4, 10, 8);
        _hintFoot.Text = "Enter вставить. Стрелки выбрать. Escape закрыть.";

        var stack = new DockPanel();
        DockPanel.SetDock(_hintHead, Dock.Top);
        DockPanel.SetDock(_hintFoot, Dock.Bottom);
        stack.Children.Add(_hintHead);
        stack.Children.Add(_hintFoot);
        stack.Children.Add(_hintList);

        _hint.AllowsTransparency = true;
        _hint.PopupAnimation = PopupAnimation.Fade;
        _hint.Child = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.AccentText),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            MinWidth = 260,
            MaxWidth = 420,
            Child = stack
        };
        _hint.Placement = PlacementMode.Relative;
        _hint.PlacementTarget = _edit;
        _hint.StaysOpen = true;
    }

    void StyleHintList()
    {
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetValue(DockPanel.LastChildFillProperty, true);
        row.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 4, 8, 4));

        var count = new FrameworkElementFactory(typeof(TextBlock));
        count.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(HintChoice.CountText)));
        count.SetValue(TextBlock.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.FgDim));
        count.SetValue(TextBlock.FontSizeProperty, 11.0);
        count.SetValue(DockPanel.DockProperty, Dock.Right);
        count.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 0, 0, 0));
        count.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var word = new FrameworkElementFactory(typeof(TextBlock));
        word.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(HintChoice.Word)));
        word.SetValue(TextBlock.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.Fg));
        word.SetValue(TextBlock.FontFamilyProperty, CodeFont);
        word.SetValue(TextOptions.TextFormattingModeProperty, TextFormattingMode.Display);
        word.SetValue(TextBlock.FontSizeProperty, 13.0);
        word.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);

        row.AppendChild(count);
        row.AppendChild(word);
        _hintList.ItemTemplate = new DataTemplate { VisualTree = row };

        var item = new Style(typeof(ListBoxItem));
        item.Setters.Add(new Setter(System.Windows.Controls.Control.PaddingProperty, new Thickness(2, 1, 2, 1)));
        item.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty, Brushes.Transparent));
        item.Setters.Add(new Setter(System.Windows.Controls.Control.BorderThicknessProperty, new Thickness(0)));
        item.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.Fg)));
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty, TemplateTheme.Brush(TemplateTheme.AccentSoft)));
        item.Triggers.Add(selected);
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty, TemplateTheme.Brush(TemplateTheme.BtnHover)));
        item.Triggers.Add(hover);
        _hintList.ItemContainerStyle = item;
    }

    void ShowHints(bool force)
    {
        if (_doc == null || _doc.Schematic)
            return;
        string prefix = CurrentPrefix();
        if (!force && prefix.Length < 2)
        {
            _hint.IsOpen = false;
            return;
        }
        var words = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (string word in CodeHighlight.Words(_doc.Lang))
            words[word] = 0;
        foreach (Match match in Regex.Matches(_edit.Text, @"[\p{L}_][\p{L}\p{N}_]{1,}"))
        {
            words.TryGetValue(match.Value, out int n);
            words[match.Value] = n + 1;
        }
        _hintItems.Clear();
        foreach (var pair in words
            .Where(p => p.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !p.Key.Equals(prefix, StringComparison.Ordinal))
            .OrderByDescending(p => p.Key.StartsWith(prefix, StringComparison.Ordinal))
            .ThenByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Take(12))
        {
            _hintItems.Add(new HintChoice(pair.Key, pair.Value, prefix));
        }
        if (_hintItems.Count == 0)
        {
            _hint.IsOpen = false;
            return;
        }
        _hintAt = 0;
        _hintHead.Text = _hintItems.Count == 1
            ? "Подсказка из файла"
            : "Подсказки: " + _hintItems.Count;
        _hintList.ItemsSource = null;
        _hintList.ItemsSource = _hintItems;
        _hintList.SelectedIndex = 0;
        PlaceHint();
        _hint.IsOpen = true;
    }

    void PlaceHint()
    {
        var view = _edit.TextArea.TextView;
        var caret = _edit.TextArea.Caret.Position;
        var visual = view.GetVisualPosition(new TextViewPosition(caret.Line, Math.Max(1, caret.Column - CurrentPrefix().Length)), VisualYPosition.LineBottom);
        var local = visual - view.ScrollOffset;
        double gutter = _edit.ShowLineNumbers ? 52 : 8;
        double x = Math.Max(8, local.X + gutter);
        double y = local.Y + 6;
        double room = _edit.ActualHeight - y - 12;
        if (room < 120)
            y = Math.Max(8, local.Y - 28 - Math.Min(196, 28 + _hintItems.Count * 26));
        if (x + 260 > _edit.ActualWidth)
            x = Math.Max(8, _edit.ActualWidth - 268);
        _hint.HorizontalOffset = x;
        _hint.VerticalOffset = y;
    }

    void HintHover(object sender, MouseEventArgs e)
    {
        var hit = VisualTreeHelper.HitTest(_hintList, e.GetPosition(_hintList));
        DependencyObject? node = hit?.VisualHit;
        while (node != null && node is not ListBoxItem)
            node = VisualTreeHelper.GetParent(node);
        if (node is ListBoxItem row)
        {
            int at = _hintList.ItemContainerGenerator.IndexFromContainer(row);
            if (at >= 0)
            {
                _hintAt = at;
                _hintList.SelectedIndex = at;
            }
        }
    }

    string CurrentPrefix()
    {
        int caret = _edit.CaretOffset;
        string text = _edit.Text;
        int at = caret;
        while (at > 0 && (char.IsLetterOrDigit(text[at - 1]) || text[at - 1] == '_'))
            at--;
        return text[at..caret];
    }

    void MoveHint(int dir)
    {
        if (_hintList.Items.Count == 0)
            return;
        int next = Math.Clamp(_hintList.SelectedIndex + dir, 0, _hintList.Items.Count - 1);
        _hintAt = next;
        _hintList.SelectedIndex = next;
        _hintList.ScrollIntoView(_hintList.SelectedItem);
    }

    void AcceptHint()
    {
        string? word = _hintList.SelectedItem is HintChoice choice ? choice.Word : _hintList.SelectedItem as string;
        if (string.IsNullOrEmpty(word))
            return;
        string prefix = CurrentPrefix();
        int start = _edit.CaretOffset - prefix.Length;
        _edit.Document.Replace(start, prefix.Length, word);
        _edit.CaretOffset = start + word.Length;
        _hint.IsOpen = false;
        _edit.Focus();
    }

    void RefreshStatus()
    {
        if (_doc == null)
        {
            _status.Text = "";
            return;
        }
        if (_doc.Schematic)
        {
            _status.Text = CodeFiles.TitleOf(_doc.Lang) + "  только просмотр";
            return;
        }
        int line = _edit.TextArea.Caret.Line;
        int col = _edit.TextArea.Caret.Column;
        int errors = _problems.Tag is IReadOnlyList<CodeIssue> issueList ? issueList.Count : 0;
        string dirty = _doc.Dirty ? "  не сохранено" : "";
        string hits = "";
        if (_findBar.Visibility == Visibility.Visible && _find.Text.Length > 0)
        {
            try { hits = "  найдено: " + Hits().Count; }
            catch { hits = ""; }
        }
        _status.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _status.Text = "Строка " + line + ", столбец " + col
            + "  " + CodeFiles.TitleOf(_doc.Lang)
            + "  " + _doc.EncodingName
            + hits
            + (errors == 0 ? "  ошибок нет" : "  ошибок: " + errors)
            + dirty
            + (_multi.Active ? "  курсоров: " + (_multi.ExtraCount + 1) : "")
            + (CodeRun.CanRun(_doc.Path) ? "  F9 запускает" : "");
    }

    void KeepCaret()
    {
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
            return;
        if (!_edit.IsVisible)
            return;
        _edit.TextArea.Caret.CaretBrush = TemplateTheme.Brush(Color.FromRgb(0xF4, 0xF7, 0xFA));
        if (_edit.TextArea.IsKeyboardFocusWithin)
            _edit.TextArea.Caret.Show();
        if (_edit.TextArea.TextView.IsMouseOver)
            EditorCursors.KeepMouse(EditorCursors.IBeam);
    }

    void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        StoreCurrent();
        foreach (var doc in _docs.ToList())
        {
            if (!doc.Dirty)
                continue;
            ShowDoc(doc);
            if (!AskSave(doc))
            {
                e.Cancel = true;
                return;
            }
        }
    }

    void BindFolds()
    {
        if (_fold != null)
        {
            FoldingManager.Uninstall(_fold);
            _fold = null;
        }
        if (_doc == null || _doc.Schematic || _doc.PlainOnly)
            return;
        _fold = FoldingManager.Install(_edit.TextArea);
        RefreshFolds();
    }

    void RefreshFolds()
    {
        if (_fold == null || _doc == null || _edit.Document == null)
            return;
        if (_doc.Lang is "xml" or "html")
            new XmlFoldingStrategy().UpdateFoldings(_fold, _edit.Document);
        else
            BraceFolding.Update(_fold, _edit.Document);
        PulseScrollSoon();
    }

    void Watch(Doc doc)
    {
        StopWatch();
        if (string.IsNullOrWhiteSpace(doc.Path) || !File.Exists(doc.Path) || doc.Schematic)
            return;
        try
        {
            string? dir = Path.GetDirectoryName(doc.Path);
            if (string.IsNullOrWhiteSpace(dir))
                return;
            _watch = new FileSystemWatcher(dir, Path.GetFileName(doc.Path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            _watch.Changed += (_, _) => Dispatcher.BeginInvoke(() => { _watchWait.Stop(); _watchWait.Start(); });
            _watch.Renamed += (_, _) => Dispatcher.BeginInvoke(() => { _watchWait.Stop(); _watchWait.Start(); });
            _watch.EnableRaisingEvents = true;
        }
        catch
        {
            StopWatch();
        }
    }

    void StopWatch()
    {
        try { _watch?.Dispose(); } catch { /* наблюдатель уже закрыт */ }
        _watch = null;
    }

    void ReloadFromDisk()
    {
        if (_doc == null || string.IsNullOrWhiteSpace(_doc.Path) || !File.Exists(_doc.Path) || _doc.Schematic)
            return;
        string stamp = StampOf(_doc.Path);
        if (stamp == _doc.Stamp)
            return;
        if (_doc.Dirty)
        {
            _status.Text = "Файл на диске изменился. Сохраните или откройте снова.";
            return;
        }
        try
        {
            CodeText read = CodeCodec.Read(_doc.Path);
            _loading = true;
            _doc.EncodingName = read.EncodingName;
            _doc.Bom = read.Bom;
            _doc.NewLine = read.NewLine;
            _doc.Document = new TextDocument(read.Text);
            _doc.Saved = read.Text;
            _doc.Stamp = stamp;
            _edit.Document = _doc.Document;
            _loading = false;
            BindFolds();
            ScanCheck(false);
            RefreshStatus();
        }
        catch
        {
            _loading = false;
        }
    }

    static string StampOf(string path)
    {
        var info = new FileInfo(path);
        return info.LastWriteTimeUtc.Ticks + ":" + info.Length;
    }

    void Remember(string path)
    {
        _recent.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, path);
        while (_recent.Count > 12)
            _recent.RemoveAt(_recent.Count - 1);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentPath)!);
            File.WriteAllText(RecentPath, JsonSerializer.Serialize(_recent));
        }
        catch { /* список недавних не обязателен */ }
    }

    void LoadRecent()
    {
        try
        {
            if (!File.Exists(RecentPath))
                return;
            var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentPath));
            if (list != null)
                _recent.AddRange(list.Where(File.Exists).Take(12));
        }
        catch { /* список недавних не обязателен */ }
    }

    static string RecentPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "code-recent.json");

    static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 6, 6)
    };

    sealed class HintChoice
    {
        public HintChoice(string word, int count, string prefix)
        {
            Word = word;
            Count = count;
            Prefix = prefix;
        }

        public string Word { get; }
        public int Count { get; }
        public string Prefix { get; }
        public string CountText => Count <= 0 ? "слово языка" : Count + " " + Raz(Count);

        static string Raz(int n)
        {
            int n10 = n % 10;
            int n100 = n % 100;
            if (n10 == 1 && n100 != 11)
                return "раз";
            if (n10 is >= 2 and <= 4 && n100 is < 12 or > 14)
                return "раза";
            return "раз";
        }
    }

    sealed class Doc
    {
        public string Path = "";
        public string Lang = "text";
        public string EncodingName = "UTF 8";
        public bool Bom;
        public string NewLine = "\n";
        public string Saved = "";
        public bool Dirty;
        public bool Schematic;
        public bool PlainOnly;
        public string Plain = "";
        public string Stamp = "";
        public TextDocument? Document;
    }

    sealed class HitPainter : IBackgroundRenderer
    {
        readonly List<(int At, int Len)> _hits = new();
        public KnownLayer Layer => KnownLayer.Selection;
        public void Clear() => _hits.Clear();
        public void Add(int at, int len) => _hits.Add((at, len));
        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid)
                return;
            var brush = TemplateTheme.Brush(Color.FromArgb(0x66, 0xC4, 0x8A, 0x2A));
            foreach (var hit in _hits)
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = hit.At, Length = hit.Len }))
                    drawingContext.DrawRectangle(brush, null, rect);
            }
        }
    }

    sealed class IssuePainter : IBackgroundRenderer
    {
        readonly List<CodeIssue> _issues = new();
        public KnownLayer Layer => KnownLayer.Selection;
        public void Clear() => _issues.Clear();
        public void Add(CodeIssue issue) => _issues.Add(issue);
        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid || textView.Document == null)
                return;
            var pen = new System.Windows.Media.Pen(TemplateTheme.Brush(Color.FromRgb(0xE0, 0x6C, 0x75)), 1.4);
            foreach (var issue in _issues)
            {
                if (issue.Line < 1 || issue.Line > textView.Document.LineCount)
                    continue;
                var line = textView.Document.GetLineByNumber(issue.Line);
                int start = Math.Min(line.EndOffset, line.Offset + Math.Max(0, issue.Column - 1));
                int len = Math.Max(1, Math.Min(issue.Length, line.EndOffset - start));
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, Length = len }))
                    drawingContext.DrawLine(pen, new Point(rect.Left, rect.Bottom - 1), new Point(rect.Right, rect.Bottom - 1));
            }
        }
    }

    sealed class BracePainter : IBackgroundRenderer
    {
        int _a = -1;
        int _b = -1;
        public KnownLayer Layer => KnownLayer.Selection;

        public void Update(TextEditor edit)
        {
            _a = -1;
            _b = -1;
            if (edit.Document == null || edit.Document.TextLength == 0)
                return;
            int caret = Math.Clamp(edit.CaretOffset, 0, edit.Document.TextLength);
            int at = caret > 0 ? caret - 1 : 0;
            if (caret < edit.Document.TextLength && IsBrace(edit.Document.GetCharAt(caret)))
                at = caret;
            else if (caret == 0 || !IsBrace(edit.Document.GetCharAt(at)))
                return;
            char open = edit.Document.GetCharAt(at);
            int other = Match(edit.Document, at, open);
            if (other < 0)
                return;
            _a = at;
            _b = other;
        }

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid || _a < 0)
                return;
            var brush = TemplateTheme.Brush(Color.FromArgb(0x55, 0x6E, 0xE0, 0xC4));
            foreach (int at in new[] { _a, _b })
            {
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = at, Length = 1 }))
                    drawingContext.DrawRectangle(brush, null, rect);
            }
        }

        static bool IsBrace(char c) => c is '(' or ')' or '[' or ']' or '{' or '}';

        static int Match(TextDocument doc, int at, char c)
        {
            bool forward = c is '(' or '[' or '{';
            char want = c switch
            {
                '(' => ')',
                ')' => '(',
                '[' => ']',
                ']' => '[',
                '{' => '}',
                _ => '{'
            };
            int dir = forward ? 1 : -1;
            int depth = 0;
            for (int i = at; i >= 0 && i < doc.TextLength; i += dir)
            {
                char x = doc.GetCharAt(i);
                if (x == c)
                    depth++;
                else if (x == want)
                {
                    depth--;
                    if (depth == 0)
                        return i;
                }
            }
            return -1;
        }
    }

    static class BraceFolding
    {
        public static void Update(FoldingManager manager, TextDocument document)
        {
            var folds = new List<NewFolding>();
            var stack = new Stack<int>();
            string text = document.Text;
            bool inStr = false;
            char quote = '\0';
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (inStr)
                {
                    if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                    if (c == quote) inStr = false;
                    continue;
                }
                if (c is '"' or '\'')
                {
                    inStr = true;
                    quote = c;
                    continue;
                }
                if (c == '{')
                    stack.Push(i);
                else if (c == '}' && stack.Count > 0)
                {
                    int start = stack.Pop();
                    if (document.GetLineByOffset(start).LineNumber != document.GetLineByOffset(i).LineNumber)
                        folds.Add(new NewFolding(start, i + 1));
                }
            }
            folds.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
            manager.UpdateFoldings(folds, -1);
        }
    }
}
