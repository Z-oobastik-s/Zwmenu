using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Binding = System.Windows.Data.Binding;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>
/// Две папки рядом: где новее и где папки нет. Список показывает папку целиком, без сборки и git.
/// Вторая папка может быть на этом компьютере или на втором.
/// </summary>
public sealed class CompareWindow : Window
{
    static CompareWindow? _open;

    readonly TextBox _left = TemplateTheme.Field();
    readonly TextBox _right = TemplateTheme.Field();
    readonly CheckBox _peer = TemplateTheme.Tick("На втором компьютере");
    readonly CheckBox _same = TemplateTheme.Tick("Показать одинаковые");
    readonly TextBox _filter = TemplateTheme.Field();
    readonly TextBlock _status = new()
    {
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 6),
        FontSize = 13
    };
    readonly ListBox _list = TemplateTheme.DarkList();
    readonly TextBox _detail = TemplateTheme.Field(true);
    readonly WrapPanel _recent = new() { Margin = new Thickness(0, 0, 0, 4) };
    readonly ObservableCollection<Row> _rows = new();
    readonly ICollectionView _view;
    readonly DispatcherTimer _filterWait = new() { Interval = TimeSpan.FromMilliseconds(140) };

    CancellationTokenSource? _run;
    int _gen;
    int _detailGen;
    readonly List<FolderCompare.Hit> _saved = new();
    string _leftRoot = "";
    string _rightRoot = "";
    bool _peerSide;
    int _unread;
    bool _ready;

    public static void Show(string? left)
    {
        var window = _open;
        if (window == null)
        {
            window = new CompareWindow();
            _open = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_open, window))
                    _open = null;
            };
        }

        if (!window.IsVisible)
            window.Show();
        window.Activate();
        if (!string.IsNullOrWhiteSpace(left))
        {
            window._run?.Cancel();
            Interlocked.Increment(ref window._gen);
            window._left.Text = left.Trim();
            window._rows.Clear();
            window._detail.Text = "";
            window._status.Text = "Первая папка подставлена. Укажи вторую и нажми Сравнить.";
        }
    }

    CompareWindow()
    {
        Title = "Сравнение папок";
        Width = 1080;
        Height = 760;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        TemplateTheme.StyleWindow(this);

        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = Keep;
        _list.ItemsSource = _view;
        _list.ItemTemplate = RowTemplate();
        _list.BorderThickness = new Thickness(1);
        HideBars(_list);
        _list.SelectionChanged += (_, _) => OnPick();
        _list.MouseDoubleClick += (_, _) => OpenRow();

        _detail.IsReadOnly = true;
        _detail.Height = 168;
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.Margin = new Thickness(0, 8, 0, 0);
        HideBars(_detail);

        _filter.Width = 220;
        _filter.Margin = new Thickness(8, 0, 0, 6);
        _filter.ToolTip = "Фильтр по имени";
        _peer.Margin = new Thickness(0, 6, 12, 6);
        _peer.VerticalAlignment = VerticalAlignment.Center;
        _same.Margin = new Thickness(8, 6, 0, 6);
        _same.VerticalAlignment = VerticalAlignment.Center;
        _same.Checked += (_, _) => Paint();
        _same.Unchecked += (_, _) => Paint();
        _filter.TextChanged += (_, _) =>
        {
            _filterWait.Stop();
            _filterWait.Start();
        };
        _filterWait.Tick += (_, _) =>
        {
            _filterWait.Stop();
            _view.Refresh();
        };
        TemplateTheme.Hint(_peer, "Вторая папка лежит на другом компьютере. Обзор покажет его диски.");

        var form = new StackPanel { Margin = new Thickness(14, 12, 14, 0) };
        form.Children.Add(PathRow("Здесь", _left, () => BrowseLocal(_left)));
        form.Children.Add(PathRow("Другая", _right, BrowseRight));
        var tools = new WrapPanel();
        tools.Children.Add(_peer);
        tools.Children.Add(TemplateTheme.Pill("Сравнить", Start, accent: true));
        tools.Children.Add(_same);
        tools.Children.Add(_filter);
        form.Children.Add(tools);
        form.Children.Add(_recent);
        form.Children.Add(_status);

        var root = new DockPanel { Background = TemplateTheme.Brush(TemplateTheme.BgDeep) };
        DockPanel.SetDock(form, Dock.Top);
        DockPanel.SetDock(_detail, Dock.Bottom);
        _detail.Margin = new Thickness(14, 0, 14, 12);
        _list.Margin = new Thickness(14, 0, 14, 0);
        root.Children.Add(form);
        root.Children.Add(_detail);
        root.Children.Add(_list);
        Content = root;

        Closed += (_, _) => _run?.Cancel();
        LoadRecent();
        _status.Text = "Выбери две папки. Одинаковые файлы с разным временем не считаются новее.";
    }

    bool Keep(object item)
    {
        if (item is not Row row)
            return false;
        if (row.Quiet && _same.IsChecked != true)
            return false;
        string query = _filter.Text.Trim();
        if (query.Length == 0)
            return true;
        return row.Path.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Mark.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    static Grid PathRow(string label, TextBox box, Action browse)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = new TextBlock
        {
            Text = label,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        Grid.SetColumn(box, 1);
        box.Margin = new Thickness(0, 0, 8, 0);
        var button = TemplateTheme.Pill("Обзор", browse);
        button.Margin = new Thickness(0, 0, 0, 0);
        Grid.SetColumn(button, 2);
        grid.Children.Add(caption);
        grid.Children.Add(box);
        grid.Children.Add(button);
        return grid;
    }

    void BrowseLocal(TextBox box)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Папка для сравнения",
            UseDescriptionForTitle = true
        };
        string current = box.Text.Trim();
        if (Directory.Exists(current))
            dialog.SelectedPath = current;
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && dialog.SelectedPath.Length > 0)
            box.Text = dialog.SelectedPath;
    }

    void BrowseRight()
    {
        if (_peer.IsChecked == true)
        {
            if (!EdgeShareService.Shared.Linked)
            {
                _status.Text = "Второй компьютер не подключён.";
                return;
            }

            string? path = PeerFolderWindow.Pick();
            if (!string.IsNullOrWhiteSpace(path))
                _right.Text = path;
            return;
        }

        BrowseLocal(_right);
    }

    async void Start()
    {
        string left = _left.Text.Trim();
        string right = _right.Text.Trim();
        bool peer = _peer.IsChecked == true;
        if (left.Length == 0 || right.Length == 0)
        {
            _status.Text = "Нужны две папки.";
            return;
        }

        if (!Directory.Exists(left))
        {
            _status.Text = "Первая папка не найдена.";
            return;
        }

        if (!peer && !Directory.Exists(right))
        {
            _status.Text = "Вторая папка не найдена.";
            return;
        }

        if (peer && !EdgeShareService.Shared.Linked)
        {
            _status.Text = "Второй компьютер не подключён.";
            return;
        }

        int gen = Interlocked.Increment(ref _gen);
        _run?.Cancel();
        _run = new CancellationTokenSource();
        var token = _run.Token;
        _detail.Text = "";
        _rows.Clear();
        _ready = false;
        try
        {
            _status.Text = "Смотрю первую папку...";
            var leftTree = await Task.Run(() => FolderCompare.Scan(left, token, msg => Post(gen, msg)), token);
            if (gen != _gen)
                return;
            if (leftTree.Error.Length > 0)
            {
                _status.Text = leftTree.Error;
                return;
            }

            FolderCompare.Tree rightTree;
            if (peer)
            {
                _status.Text = "Смотрю папку на втором компьютере...";
                var remote = await FolderPeer.SnapAsync(right, token);
                if (gen != _gen)
                    return;
                if (remote == null)
                {
                    _status.Text = "Второй компьютер не ответил. Обнови его и попробуй ещё раз.";
                    return;
                }

                if (remote.Error.Length > 0)
                {
                    _status.Text = remote.Error;
                    return;
                }

                rightTree = remote;
            }
            else
            {
                _status.Text = "Смотрю вторую папку...";
                rightTree = await Task.Run(() => FolderCompare.Scan(right, token, msg => Post(gen, msg)), token);
                if (gen != _gen)
                    return;
                if (rightTree.Error.Length > 0)
                {
                    _status.Text = rightTree.Error;
                    return;
                }
            }

            if (gen != _gen)
                return;
            var hits = FolderCompare.Diff(leftTree, rightTree);
            ShowHits(left, right, peer, hits, leftTree.Unread + rightTree.Unread);
            Remember(left, right, peer);
        }
        catch (OperationCanceledException)
        {
            if (gen == _gen)
                _status.Text = "Остановлено.";
        }
        catch
        {
            if (gen == _gen)
                _status.Text = "Сравнение оборвалось.";
        }
    }

    void Post(int gen, string msg)
    {
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (gen == _gen)
                    _status.Text = msg;
            });
        }
        catch
        {
            /* окно уже закрыто */
        }
    }

    void ShowHits(string left, string right, bool peer, List<FolderCompare.Hit> hits, int unread)
    {
        _leftRoot = left;
        _rightRoot = right;
        _peerSide = peer;
        _saved.Clear();
        _saved.AddRange(hits);
        _unread = unread;
        _ready = true;
        Paint();
    }

    void Paint()
    {
        if (!_ready)
            return;
        var bundles = FolderCompare.Fold(_saved, _same.IsChecked == true);
        _rows.Clear();
        int there = 0, here = 0, other = 0;
        foreach (var bundle in bundles)
        {
            bool quiet = bundle.Kind is FolderCompare.Kind.Same or FolderCompare.Kind.TimeOnly;
            if (!quiet)
            {
                if (bundle.Kind is FolderCompare.Kind.NewerRight or FolderCompare.Kind.OnlyRight)
                    there++;
                else if (bundle.Kind is FolderCompare.Kind.NewerLeft or FolderCompare.Kind.OnlyLeft)
                    here++;
                else
                    other++;
            }

            _rows.Add(new Row
            {
                Mark = Mark(bundle.Kind, bundle.Note),
                Path = bundle.Path,
                Rel = bundle.Rel,
                Meta = bundle.Folder || bundle.File == null ? bundle.Meta : Meta(bundle.File),
                Note = bundle.Note,
                MarkBrush = bundle.Note.StartsWith("И тут и там")
                    ? TemplateTheme.Brush(TemplateTheme.StatusWarn)
                    : BrushOf(bundle.Kind),
                Quiet = quiet,
                Folder = bundle.Folder,
                Kind = bundle.Kind,
                Hit = bundle.File
            });
        }

        _view.Refresh();
        _status.Text = Summary(there, here, other);
    }

    string Summary(int there, int here, int other)
    {
        bool real = false, time = false;
        foreach (var hit in _saved)
        {
            if (FolderCompare.Noise(hit))
                continue;
            if (hit.Kind == FolderCompare.Kind.TimeOnly)
                time = true;
            else if (hit.Kind != FolderCompare.Kind.Same)
                real = true;
        }

        string text;
        if (!real && !time)
            text = "Папки совпадают. Сборку, gradle и git не считаю.";
        else if (!real)
            text = "Содержимое одно и то же. Время отличается, на это можно не смотреть. Сборку, gradle и git не считаю.";
        else
        {
            text = "К копированию " + (there + here + other) + " папок: там " + there + ", здесь " + here;
            if (other > 0)
                text += ", с обеих сторон " + other;
            text += ". Сборку, gradle и git не считаю.";
        }

        if (_unread > 0)
            text += " Не прочиталось " + _unread + ".";
        if (_peerSide)
            text += " Вторая папка на другом компьютере.";
        return text;
    }

    static string Mark(FolderCompare.Kind kind, string note) => kind switch
    {
        FolderCompare.Kind.OnlyLeft => "только здесь",
        FolderCompare.Kind.OnlyRight => "только там",
        FolderCompare.Kind.NewerLeft => "новее здесь",
        FolderCompare.Kind.NewerRight => "новее там",
        FolderCompare.Kind.TimeOnly => "время разное",
        FolderCompare.Kind.Same => "одинаковые",
        FolderCompare.Kind.Unknown when note.StartsWith("И тут и там") => "и тут и там",
        FolderCompare.Kind.Unknown when note.StartsWith("Содержимое разное") => "разное",
        _ => "не сверил"
    };

    static Brush BrushOf(FolderCompare.Kind kind) => kind switch
    {
        FolderCompare.Kind.NewerLeft or FolderCompare.Kind.OnlyLeft => TemplateTheme.Brush(TemplateTheme.StatusOk),
        FolderCompare.Kind.NewerRight or FolderCompare.Kind.OnlyRight => TemplateTheme.Brush(TemplateTheme.StatusWarn),
        FolderCompare.Kind.Unknown => TemplateTheme.Brush(TemplateTheme.Danger),
        _ => TemplateTheme.Brush(TemplateTheme.FgDim)
    };

    static string Meta(FolderCompare.Hit hit)
    {
        if (hit.Entry.Length > 0)
            return "внутри  " + When(hit.Left?.Ticks ?? 0) + "    " + When(hit.Right?.Ticks ?? 0);
        if (hit.Left != null && hit.Right != null)
            return Bytes(hit.Left.Size) + "  " + When(hit.Left.Ticks) + "    " + Bytes(hit.Right.Size) + "  " + When(hit.Right.Ticks);
        var one = hit.Left ?? hit.Right;
        return one == null ? "" : Bytes(one.Size) + "  " + When(one.Ticks);
    }

    static string When(long ticks)
    {
        if (ticks <= 0)
            return "";
        var time = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();
        return time.ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
    }

    static string Bytes(long size)
    {
        if (size < 1024)
            return size + " Б";
        if (size < 1024 * 1024)
            return (size / 1024d).ToString("0.#") + " КБ";
        if (size < 1024L * 1024 * 1024)
            return (size / 1024d / 1024d).ToString("0.#") + " МБ";
        return (size / 1024d / 1024d / 1024d).ToString("0.##") + " ГБ";
    }

    async void OnPick()
    {
        if (_list.SelectedItem is not Row row)
        {
            _detail.Text = "";
            return;
        }

        _detail.Text = row.Note;
        if (row.Hit == null || !row.Hit.Text)
            return;
        int mine = ++_detailGen;
        _detail.Text = "Читаю строки...";
        try
        {
            byte[]? remote = null;
            if (_peerSide && row.Hit.Right != null)
                remote = await FolderPeer.BlobAsync(_rightRoot, row.Hit.Right.Rel, row.Hit.Entry, CancellationToken.None);
            if (mine != _detailGen)
                return;
            string text = FolderCompare.Explain(_leftRoot, _peerSide ? null : _rightRoot, row.Hit, remote);
            if (mine != _detailGen)
                return;
            _detail.Text = text.Length == 0 ? row.Note : row.Note + "\n\n" + text;
        }
        catch
        {
            if (mine == _detailGen)
                _detail.Text = "Строки не прочитались.";
        }
    }

    void OpenRow()
    {
        if (_list.SelectedItem is not Row row)
            return;
        if (row.Folder)
        {
            OpenDir(row);
            return;
        }

        if (row.Hit == null)
        {
            OpenSaved(row.Rel, false);
            return;
        }

        string? root = row.Hit.Left != null ? _leftRoot : !_peerSide ? _rightRoot : null;
        var file = row.Hit.Left ?? (!_peerSide ? row.Hit.Right : null);
        if (root == null || file == null)
        {
            OpenSaved(row.Rel, false);
            return;
        }

        try
        {
            string full = FolderCompare.ToFull(root, file.Rel);
            if (File.Exists(full))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            _status.Text = "Файл не открылся.";
        }
    }

    void OpenDir(Row row)
    {
        bool fromRight = row.Kind is FolderCompare.Kind.OnlyRight or FolderCompare.Kind.NewerRight;
        string root = fromRight && !_peerSide ? _rightRoot : _leftRoot;
        try
        {
            string full = row.Rel.Length == 0 ? root : FolderCompare.ToFull(root, row.Rel);
            if (Directory.Exists(full))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
                return;
            }

            _status.Text = fromRight && _peerSide
                ? "Эта папка только на втором компьютере."
                : "Папка не открылась.";
        }
        catch
        {
            _status.Text = "Папка не открылась.";
        }
    }

    void OpenSaved(string rel, bool folder)
    {
        if (rel.Length == 0)
            return;
        try
        {
            string full = FolderCompare.ToFull(_leftRoot, rel);
            if (folder ? Directory.Exists(full) : File.Exists(full))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
                return;
            }

            if (_peerSide)
                return;
            full = FolderCompare.ToFull(_rightRoot, rel);
            if (folder ? Directory.Exists(full) : File.Exists(full))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
        }
        catch
        {
            _status.Text = "Файл не открылся.";
        }
    }

    void LoadRecent()
    {
        _recent.Children.Clear();
        foreach (var item in ReadRecent())
        {
            string caption = Short(item.Left) + "  →  " + Short(item.Right) + (item.Peer ? "  ·  второй" : "");
            var saved = item;
            _recent.Children.Add(TemplateTheme.Pill(caption, () =>
            {
                _left.Text = saved.Left;
                _right.Text = saved.Right;
                _peer.IsChecked = saved.Peer;
            }));
        }
    }

    void Remember(string left, string right, bool peer)
    {
        var items = ReadRecent();
        items.RemoveAll(item =>
            string.Equals(item.Left, left, StringComparison.OrdinalIgnoreCase)
            && string.Equals(item.Right, right, StringComparison.OrdinalIgnoreCase)
            && item.Peer == peer);
        items.Insert(0, new Recent { Left = left, Right = right, Peer = peer });
        if (items.Count > 6)
            items.RemoveRange(6, items.Count - 6);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RecentPath())!);
            File.WriteAllText(RecentPath(), JsonSerializer.Serialize(items));
        }
        catch
        {
            /* список не обязателен */
        }

        LoadRecent();
    }

    static List<Recent> ReadRecent()
    {
        try
        {
            if (!File.Exists(RecentPath()))
                return new List<Recent>();
            return JsonSerializer.Deserialize<List<Recent>>(File.ReadAllText(RecentPath())) ?? new List<Recent>();
        }
        catch
        {
            return new List<Recent>();
        }
    }

    static string RecentPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zwmenu", "compare.json");

    static string Short(string path)
    {
        if (path.Length <= 34)
            return path;
        return "…" + path[^32..];
    }

    static DataTemplate RowTemplate()
    {
        var mark = new FrameworkElementFactory(typeof(TextBlock));
        mark.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Mark)));
        mark.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Row.MarkBrush)));
        mark.SetValue(TextBlock.WidthProperty, 118.0);
        mark.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        mark.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        mark.SetValue(DockPanel.DockProperty, Dock.Left);

        var meta = new FrameworkElementFactory(typeof(TextBlock));
        meta.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Meta)));
        meta.SetValue(TextBlock.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.FgDim));
        meta.SetValue(TextBlock.MarginProperty, new Thickness(12, 0, 0, 0));
        meta.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        meta.SetValue(DockPanel.DockProperty, Dock.Right);

        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetBinding(TextBlock.TextProperty, new Binding(nameof(Row.Path)));
        path.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        path.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var panel = new FrameworkElementFactory(typeof(DockPanel));
        panel.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 5, 8, 5));
        panel.AppendChild(mark);
        panel.AppendChild(meta);
        panel.AppendChild(path);
        return new DataTemplate { VisualTree = panel };
    }

    internal static void HideBars(FrameworkElement host)
    {
        ScrollViewer.SetVerticalScrollBarVisibility(host, ScrollBarVisibility.Hidden);
        ScrollViewer.SetHorizontalScrollBarVisibility(host, ScrollBarVisibility.Disabled);
        var style = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar));
        style.Setters.Add(new Setter(WidthProperty, 0.0));
        style.Setters.Add(new Setter(MinWidthProperty, 0.0));
        style.Setters.Add(new Setter(HeightProperty, 0.0));
        style.Setters.Add(new Setter(MinHeightProperty, 0.0));
        style.Setters.Add(new Setter(OpacityProperty, 0.0));
        style.Setters.Add(new Setter(IsHitTestVisibleProperty, false));
        style.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        host.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = style;
    }

    sealed class Row
    {
        public string Mark { get; init; } = "";
        public string Path { get; init; } = "";
        public string Rel { get; init; } = "";
        public string Meta { get; init; } = "";
        public string Note { get; init; } = "";
        public Brush MarkBrush { get; init; } = Brushes.Transparent;
        public bool Quiet { get; init; }
        public bool Folder { get; init; }
        public FolderCompare.Kind Kind { get; init; }
        public FolderCompare.Hit? Hit { get; init; }
    }

    sealed class Recent
    {
        public string Left { get; set; } = "";
        public string Right { get; set; } = "";
        public bool Peer { get; set; }
    }
}

/// <summary>Выбор папки на втором компьютере: сначала диски, потом вход внутрь.</summary>
sealed class PeerFolderWindow : Window
{
    readonly ListBox _names = TemplateTheme.DarkList();
    readonly TextBlock _status = new()
    {
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
        Margin = new Thickness(14, 10, 14, 8),
        TextWrapping = TextWrapping.Wrap,
        FontSize = 13
    };
    string _path = "";
    string? _chosen;
    int _gen;

    public static string? Pick()
    {
        var window = new PeerFolderWindow();
        window.ShowDialog();
        return window._chosen;
    }

    PeerFolderWindow()
    {
        Title = "Папка на втором компьютере";
        Width = 520;
        Height = 460;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        TemplateTheme.StyleWindow(this);
        CompareWindow.HideBars(_names);
        _names.MouseDoubleClick += (_, _) => Enter();

        var buttons = new WrapPanel { Margin = new Thickness(14, 0, 14, 12) };
        buttons.Children.Add(TemplateTheme.Pill("Назад", Back));
        buttons.Children.Add(TemplateTheme.Pill("Эта папка", Choose, accent: true));
        DockPanel.SetDock(_status, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        _names.Margin = new Thickness(14, 0, 14, 8);
        var root = new DockPanel { Background = TemplateTheme.Brush(TemplateTheme.BgDeep) };
        root.Children.Add(_status);
        root.Children.Add(buttons);
        root.Children.Add(_names);
        Content = root;
        Loaded += (_, _) => Load();
    }

    async void Load()
    {
        int gen = ++_gen;
        _status.Text = _path.Length == 0 ? "Диски второго компьютера" : _path;
        _names.Items.Clear();
        string? text;
        try { text = await FolderPeer.ListAsync(_path, CancellationToken.None); }
        catch { text = null; }
        if (gen != _gen)
            return;
        if (text == null)
        {
            _status.Text = "Второй компьютер не ответил. Обнови его и попробуй ещё раз.";
            return;
        }

        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            _names.Items.Add(line);
        if (_names.Items.Count == 0 && _path.Length > 0)
            _status.Text = _path + "  ·  внутри нет папок, можно выбрать её";
    }

    void Enter()
    {
        if (_names.SelectedItem is not string name || name.Length == 0)
            return;
        _path = _path.Length == 0 ? name : Path.Combine(_path, name);
        Load();
    }

    void Back()
    {
        if (_path.Length == 0)
            return;
        var parent = Directory.GetParent(_path);
        _path = parent?.FullName ?? "";
        Load();
    }

    void Choose()
    {
        if (_path.Length == 0)
        {
            _status.Text = "Сначала зайди в диск.";
            return;
        }

        _chosen = _path;
        DialogResult = true;
    }
}
