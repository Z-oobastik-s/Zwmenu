using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Zwmenu.Services;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using Ellipse = System.Windows.Shapes.Ellipse;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.IO.Path;

namespace Zwmenu.Overlay;

/// <summary>
/// Круглые полки: папки слева жемчужинами, типы снизу кругами.
/// Веер и превью открываются только у курсора, обои почти не закрываются.
/// </summary>
static class ShelfDock
{
    const int Pearl = 42;
    const int TypeOrb = 46;
    const int FanOrb = 52;
    const int FanPage = 7;

    static bool _want;
    static bool _busy;
    static bool _again;
    static int _folderAt;
    static int _fanPage;
    static string _sig = "";
    static string? _fanKind;
    static string? _fanFolder;
    static System.Drawing.Point _anchor;
    static System.Drawing.Point _peekAt;
    static ShelfEntry? _peekEntry;
    static readonly List<ShelfEntry> _folders = [];
    static readonly Dictionary<string, List<ShelfEntry>> _groups = new(StringComparer.OrdinalIgnoreCase);
    static readonly List<ShelfEntry> _ghosts = [];
    static ShelfDockWindow? _left;
    static ShelfDockWindow? _bottom;
    static ShelfBinWindow? _bin;
    static ShelfFanWindow? _fan;
    static ShelfPeekWindow? _peek;
    static FileSystemWatcher? _watcher;
    static readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(160) };
    static readonly DispatcherTimer _game = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    static readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(320) };
    static readonly DispatcherTimer _peekWait = new() { Interval = TimeSpan.FromMilliseconds(90) };
    static readonly DispatcherTimer _peekHide = new() { Interval = TimeSpan.FromMilliseconds(180) };
    static readonly DispatcherTimer _away = new() { Interval = TimeSpan.FromMilliseconds(220) };
    static readonly DispatcherTimer _hoverWait = new() { Interval = TimeSpan.FromMilliseconds(70) };
    static ShelfEntry? _hoverFolder;
    static string? _hoverKind;
    static string _fanPaint = "";
    static readonly FontFamily UiFont = new("Segoe UI");

    static readonly SolidColorBrush Ink = Freeze(Color.FromArgb(0xD8, 0x10, 0x0C, 0x0A));
    static readonly SolidColorBrush InkSoft = Freeze(Color.FromArgb(0xC4, 0x10, 0x0C, 0x0A));
    static readonly SolidColorBrush RingLit = Freeze(Color.FromArgb(0xF6, 0xF6, 0xEA, 0xD4));
    static readonly SolidColorBrush RingDim = Freeze(Color.FromArgb(0xB4, 0xF0, 0xE0, 0xC8));
    static readonly SolidColorBrush Glow = Freeze(Color.FromArgb(0x28, 0xF0, 0xE0, 0xC8));
    static readonly SolidColorBrush Label = Freeze(Color.FromArgb(0xF0, 0xF6, 0xEE, 0xE6));
    static readonly SolidColorBrush Plate = Freeze(Color.FromArgb(0xB8, 0x10, 0x0C, 0x0A));
    static readonly SolidColorBrush VineInk = Freeze(Color.FromArgb(0xD0, 0xF0, 0xE0, 0xC8));
    static readonly SolidColorBrush GlyphInk = Freeze(Color.FromArgb(0xF2, 0xF6, 0xEE, 0xE6));
    static readonly FontFamily GlyphFont = new("Segoe MDL2 Assets");
    static readonly Dictionary<int, EllipseGeometry> Clips = [];

    public static void Toggle()
    {
        if (_want)
        {
            _want = false;
            StoreOpen(false);
            HideAll();
            return;
        }

        _want = true;
        StoreOpen(true);
        ApplyPresence(forceReload: true);
        if (!Visible && GameFocus.IsPlaying())
            DesktopIcons.Toast("Полка спрятана, пока идёт игра");
    }

    public static void Restore()
    {
        if (!ShelfFiles.LoadPrefs().Open)
            return;
        _want = true;
        ApplyPresence(forceReload: true);
    }

    public static void ApplyLook()
    {
        if (_want)
            Reload(force: true);
    }

    static bool Visible => _left is { IsVisible: true } || _bottom is { IsVisible: true } || _bin is { IsVisible: true };

    public static void SelfCheck() => ShelfFanMath.SelfCheck();

    static void ApplyPresence(bool forceReload)
    {
        if (!_want)
        {
            HideAll();
            _game.Stop();
            return;
        }

        if (!_game.IsEnabled)
            _game.Start();
        if (ShelfFiles.CurrentLook().HideInGame && GameFocus.IsPlaying())
        {
            HideAll();
            return;
        }

        EnsureWindows();
        StartWatch();
        if (forceReload || !Visible || _sig.Length == 0)
            Reload(force: forceReload);
        Place();
        ShowAll();
    }

    static void EnsureWindows()
    {
        _left ??= new ShelfDockWindow(vertical: true);
        _bottom ??= new ShelfDockWindow(vertical: false);
        _bin ??= new ShelfBinWindow();
        _fan ??= new ShelfFanWindow();
        _peek ??= new ShelfPeekWindow();
        _watch.Tick -= OnWatch;
        _watch.Tick += OnWatch;
        _game.Tick -= OnGame;
        _game.Tick += OnGame;
        _hide.Tick -= OnHide;
        _hide.Tick += OnHide;
        _peekWait.Tick -= OnPeekWait;
        _peekWait.Tick += OnPeekWait;
        _peekHide.Tick -= OnPeekHide;
        _peekHide.Tick += OnPeekHide;
        _away.Tick -= OnAway;
        _away.Tick += OnAway;
        _hoverWait.Tick -= OnHoverWait;
        _hoverWait.Tick += OnHoverWait;
    }

    static void OnHoverWait(object? sender, EventArgs e)
    {
        _hoverWait.Stop();
        if (!Hits(_left, 10) && !Hits(_bottom, 10))
            return;
        if (_hoverFolder is { } folder)
        {
            _fanKind = null;
            _fanFolder = folder.Launch;
            _fanPage = 0;
            ShowFolderFan(folder.Launch);
            return;
        }

        if (_hoverKind is { } kind)
        {
            _fanFolder = null;
            _fanKind = kind;
            _fanPage = 0;
            ShowTypeFan(kind);
        }
    }

    static void OnAway(object? sender, EventArgs e)
    {
        if (_fan is not { IsVisible: true })
        {
            _away.Stop();
            return;
        }

        if (!CursorNear(18))
            CloseFan();
    }

    static void OnWatch(object? sender, EventArgs e)
    {
        _watch.Stop();
        Reload(force: true);
    }

    static void OnGame(object? sender, EventArgs e)
    {
        if (!_want)
            return;
        bool hide = ShelfFiles.CurrentLook().HideInGame && GameFocus.IsPlaying();
        if (hide)
        {
            if (Visible || _fan is { IsVisible: true })
                HideAll();
            return;
        }

        if (!Visible)
            ApplyPresence(forceReload: false);
    }

    static void OnHide(object? sender, EventArgs e)
    {
        _hide.Stop();
        if (CursorNear(18))
            return;
        CloseFan();
    }

    static void OnPeekWait(object? sender, EventArgs e)
    {
        _peekWait.Stop();
        if (_peekEntry is { } entry)
            ShowPeek(entry);
    }

    static void OnPeekHide(object? sender, EventArgs e)
    {
        _peekHide.Stop();
        if (_peek is { IsMouseOver: true } || CursorNearPeek())
            return;
        _peekEntry = null;
        try { _peek?.Hide(); } catch { /* уже скрыто */ }
    }

    static void HideAll()
    {
        CloseFan();
        _left?.ClearLit();
        _bottom?.ClearLit();
        try { _left?.Hide(); } catch { /* уже скрыто */ }
        try { _bottom?.Hide(); } catch { /* уже скрыто */ }
        try { _bin?.Hide(); } catch { /* уже скрыто */ }
    }

    static void ShowAll()
    {
        _left?.Show();
        _bottom?.Show();
        _bin?.Show();
        Sink(_left);
        Sink(_bottom);
        Sink(_bin);
    }

    static void CloseFan()
    {
        _fanKind = null;
        _fanFolder = null;
        _fanPaint = "";
        _hoverFolder = null;
        _hoverKind = null;
        _hoverWait.Stop();
        _peekEntry = null;
        _peekWait.Stop();
        _peekHide.Stop();
        _away.Stop();
        _left?.ClearLit();
        _bottom?.ClearLit();
        try { _fan?.Hide(); } catch { /* уже скрыто */ }
        try { _peek?.Hide(); } catch { /* уже скрыто */ }
    }

    internal static void ArmHide()
    {
        _hide.Stop();
        _hide.Start();
    }

    internal static void KeepFan()
    {
        _hide.Stop();
        _peekHide.Stop();
    }

    static void Reload(bool force)
    {
        if (_busy)
        {
            _again = true;
            return;
        }

        _busy = true;
        _ = Task.Run(() =>
        {
            List<ShelfEntry> disk;
            try { disk = ShelfFiles.List().ToList(); }
            catch { disk = []; }
            var folders = new List<ShelfEntry>();
            var ghosts = new List<ShelfEntry>();
            var groups = new Dictionary<string, List<ShelfEntry>>(StringComparer.OrdinalIgnoreCase);
            var sig = new StringBuilder();
            foreach (var entry in disk)
            {
                sig.Append(entry.Key).Append(':').Append(entry.Stamp).Append('|');
                string kind = ShelfKind.Of(entry);
                if (kind == "folder")
                    folders.Add(entry);
                else if (kind == "ghost")
                    ghosts.Add(entry);
                else
                {
                    if (!groups.TryGetValue(kind, out var list))
                    {
                        list = [];
                        groups[kind] = list;
                    }

                    list.Add(entry);
                }
            }

            string next = sig.ToString();
            var app = Application.Current;
            app?.Dispatcher.BeginInvoke(() =>
            {
                _busy = false;
                if (!force && next == _sig && _left != null)
                {
                    if (_again)
                    {
                        _again = false;
                        Reload(force: true);
                    }

                    return;
                }

                _sig = next;
                _fanPaint = "";
                FolderPeekService.ForgetAll();
                _folders.Clear();
                _folders.AddRange(folders);
                _ghosts.Clear();
                _ghosts.AddRange(ghosts);
                _groups.Clear();
                foreach (var pair in groups)
                    _groups[pair.Key] = pair.Value;
                Paint();
                Place();
                WarmFolders();
                if (_again)
                {
                    _again = false;
                    Reload(force: true);
                }
            });
        });
    }

    static void WarmFolders()
    {
        var paths = _folders.Take(8).Select(item => item.Launch).ToList();
        if (paths.Count == 0)
            return;
        _ = Task.Run(() =>
        {
            foreach (string path in paths)
            {
                try { FolderPeekService.List(path, 24); }
                catch { /* папка позже откроется по наведению */ }
            }
        });
    }

    static void Paint()
    {
        _left?.PaintFolders(_folders, _folderAt);
        var types = new List<(string Kind, int Count)>();
        foreach (string kind in ShelfKind.TypeOrder)
        {
            if (_groups.TryGetValue(kind, out var list) && list.Count > 0)
                types.Add((kind, list.Count));
        }

        _bottom?.PaintTypes(types, _ghosts);
        if (_fanKind != null)
            ShowTypeFan(_fanKind);
        else if (_fanFolder != null)
            ShowFolderFan(_fanFolder);
    }

    static void Place()
    {
        var work = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
            ?? System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        if (_left != null)
        {
            _left.Fit();
            Point tl = RadialLayout.DeviceToDip(_left, work.Left, work.Top);
            Point br = RadialLayout.DeviceToDip(_left, work.Right, work.Bottom);
            _left.Left = tl.X + 10;
            _left.Top = tl.Y + Math.Max(24, (br.Y - tl.Y - _left.Height) / 2);
        }

        if (_bottom != null)
        {
            _bottom.Fit();
            Point tl = RadialLayout.DeviceToDip(_bottom, work.Left, work.Top);
            Point br = RadialLayout.DeviceToDip(_bottom, work.Right, work.Bottom);
            _bottom.Left = tl.X + Math.Max(8, (br.X - tl.X - _bottom.Width) / 2);
            _bottom.Top = br.Y - _bottom.Height - 8;
        }

        if (_bin != null)
        {
            _bin.Fit();
            Point tl = RadialLayout.DeviceToDip(_bin, work.Left, work.Top);
            Point br = RadialLayout.DeviceToDip(_bin, work.Right, work.Bottom);
            _bin.Left = br.X - _bin.Width - 14;
            _bin.Top = br.Y - _bin.Height - 10;
        }
    }

    internal static void HoverFolder(ShelfEntry folder, System.Drawing.Point screen)
    {
        KeepFan();
        DropPeek();
        _anchor = screen;
        bool same = _fanFolder != null
            && string.Equals(_fanFolder, folder.Launch, StringComparison.OrdinalIgnoreCase)
            && _fan is { IsVisible: true };
        _hoverFolder = folder;
        _hoverKind = null;
        if (same)
            return;
        if (_fan is { IsVisible: true })
        {
            _hoverWait.Stop();
            OnHoverWait(null, EventArgs.Empty);
            return;
        }

        _hoverWait.Stop();
        _hoverWait.Start();
    }

    internal static void HoverType(string kind, System.Drawing.Point screen)
    {
        KeepFan();
        DropPeek();
        _anchor = screen;
        bool same = string.Equals(_fanKind, kind, StringComparison.OrdinalIgnoreCase)
            && _fan is { IsVisible: true };
        _hoverFolder = null;
        _hoverKind = kind;
        if (same)
            return;
        if (_fan is { IsVisible: true })
        {
            _hoverWait.Stop();
            OnHoverWait(null, EventArgs.Empty);
            return;
        }

        _hoverWait.Stop();
        _hoverWait.Start();
    }

    static void DropPeek()
    {
        _peekEntry = null;
        _peekWait.Stop();
        _peekHide.Stop();
        try { _peek?.Hide(); } catch { /* уже скрыто */ }
    }

    internal static void OpenFolderRail()
    {
        KeepFan();
        _fanKind = null;
        _fanFolder = "";
        if (_left != null)
        {
            var hwnd = new WindowInteropHelper(_left).Handle;
            if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out RECT box))
                _anchor = new System.Drawing.Point(box.R, (box.T + box.B) / 2);
        }

        ShowFolderList();
    }

    static void ShowFolderList()
    {
        if (_fan == null)
            return;
        var slice = _folders.Skip(_folderAt).Take(FanPage).ToList();
        _fan.ShowItems(slice, folderMode: true, page: _folderAt, total: _folders.Count, bloomRight: true);
        PlaceFan(bloomRight: true);
    }

    static void ShowFolderFan(string path)
    {
        if (_fan == null)
            return;
        if (path.Length == 0)
        {
            ShowFolderList();
            return;
        }

        if (FolderPeekService.TryTakeCached(path, 24, out var cached))
        {
            PaintFolderFan(path, cached);
            return;
        }

        _fanPaint = "";
        _fan.ShowWait(bloomRight: true);
        PlaceFan(bloomRight: true);
        _ = Task.Run(() =>
        {
            IReadOnlyList<FolderPeekEntry> items;
            try { items = FolderPeekService.List(path, 24); }
            catch { items = []; }
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!string.Equals(_fanFolder, path, StringComparison.OrdinalIgnoreCase))
                    return;
                PaintFolderFan(path, items);
            });
        });
    }

    static void PaintFolderFan(string path, IReadOnlyList<FolderPeekEntry> items)
    {
        if (_fan == null)
            return;
        var mapped = items.Select(item => new ShelfEntry(
            item.Path, item.Name, 1, false, item.Path, "", item.IsImage)).ToList();
        int total = mapped.Count;
        string paint = "f|" + path + "|" + _fanPage + "|" + total;
        if (paint == _fanPaint && _fan.IsVisible)
        {
            PlaceFan(bloomRight: true);
            return;
        }

        _fanPaint = paint;
        var slice = mapped.Skip(_fanPage).Take(FanPage).ToList();
        _fan.ShowItems(slice, folderMode: false, page: _fanPage, total: total, bloomRight: true);
        PlaceFan(bloomRight: true);
    }

    static void ShowTypeFan(string kind)
    {
        if (_fan == null)
            return;
        if (!_groups.TryGetValue(kind, out var list))
            list = [];
        string paint = "t|" + kind + "|" + _fanPage + "|" + list.Count;
        if (paint == _fanPaint && _fan.IsVisible)
        {
            PlaceFan(bloomRight: false);
            return;
        }

        _fanPaint = paint;
        var slice = list.Skip(_fanPage).Take(FanPage).ToList();
        _fan.ShowItems(slice, folderMode: false, page: _fanPage, total: list.Count, bloomRight: false);
        PlaceFan(bloomRight: false);
    }

    static void PlaceFan(bool bloomRight)
    {
        var fan = _fan;
        if (fan == null)
            return;
        if (!fan.IsVisible)
        {
            fan.Left = -8000;
            fan.Top = -8000;
            fan.Show();
        }

        fan.Fit();
        Point dip = RadialLayout.DeviceToDip(fan, _anchor.X, _anchor.Y);
        var work = SystemParameters.WorkArea;
        double left;
        double top;
        if (bloomRight)
        {
            left = (_left?.Left ?? dip.X) + (_left?.Width ?? 52) + 8;
            top = dip.Y - fan.Height / 2;
        }
        else
        {
            left = dip.X - fan.Width / 2;
            top = (_bottom?.Top ?? dip.Y) - fan.Height - 8;
        }

        if (left < work.Left + 4)
            left = work.Left + 4;
        if (left + fan.Width > work.Right - 4)
            left = work.Right - fan.Width - 4;
        if (top < work.Top + 4)
            top = work.Top + 4;
        if (top + fan.Height > work.Bottom - 4)
            top = work.Bottom - fan.Height - 4;
        fan.Left = left;
        fan.Top = top;
        fan.Show();
        Sink(fan);
        if (!_away.IsEnabled)
            _away.Start();
    }

    internal static void WheelFan(int delta)
    {
        int step = delta > 0 ? -FanPage : FanPage;
        if (_fanFolder is { Length: > 0 })
        {
            _fanPage = Math.Max(0, _fanPage + step);
            ShowFolderFan(_fanFolder);
            return;
        }

        if (_fanFolder is { Length: 0 })
        {
            _folderAt = Math.Max(0, Math.Min(Math.Max(0, _folders.Count - FanPage), _folderAt + step));
            ShowFolderList();
            return;
        }

        if (_fanKind != null && _groups.TryGetValue(_fanKind, out var list))
        {
            int max = Math.Max(0, list.Count - FanPage);
            _fanPage = Math.Clamp(_fanPage + step, 0, max);
            ShowTypeFan(_fanKind);
        }
    }

    internal static void WheelFolders(int delta)
    {
        int step = delta > 0 ? -1 : 1;
        int max = Math.Max(0, _folders.Count - 8);
        _folderAt = Math.Clamp(_folderAt + step, 0, max);
        _left?.PaintFolders(_folders, _folderAt);
        _left?.Fit();
        Place();
    }

    internal static void AskPeek(ShelfEntry entry, System.Drawing.Point screen)
    {
        _peekEntry = entry;
        _peekAt = screen;
        _peekHide.Stop();
        _peekWait.Stop();
        _peekWait.Start();
        KeepFan();
    }

    internal static void HidePeekSoon()
    {
        _peekHide.Stop();
        _peekHide.Start();
    }

    static void ShowPeek(ShelfEntry entry)
    {
        if (_peek == null || _fan == null)
            return;
        _peek.ShowFor(entry);
        if (!_peek.IsVisible)
        {
            _peek.Left = -8000;
            _peek.Top = -8000;
            _peek.Show();
        }

        _peek.Fit();
        Point dip = RadialLayout.DeviceToDip(_peek, _peekAt.X, _peekAt.Y);
        double left = dip.X + 28;
        double top = dip.Y - _peek.Height / 2;
        var work = SystemParameters.WorkArea;
        if (left + _peek.Width > work.Right - 4)
            left = dip.X - _peek.Width - 28;
        if (top + _peek.Height > work.Bottom - 4)
            top = work.Bottom - _peek.Height - 4;
        _peek.Left = Math.Max(work.Left + 4, left);
        _peek.Top = Math.Max(work.Top + 4, top);
        _peek.Show();
        Sink(_peek);
    }

    internal static void Open(ShelfEntry entry)
    {
        string path = entry.Launch;
        bool ghost = entry.Ghost;
        _ = Task.Run(() =>
        {
            try
            {
                if (ghost)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", path) { UseShellExecute = true })?.Dispose();
                    return;
                }

                if (Directory.Exists(path))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", path) { UseShellExecute = true })?.Dispose();
                    return;
                }

                if (CodeFiles.CanOpen(path))
                {
                    CodeEditorWindow.ShowFile(path);
                    return;
                }

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            }
            catch
            {
                Application.Current?.Dispatcher.BeginInvoke(() => DesktopIcons.Toast("Не открылось"));
            }
        });
    }

    internal static void TakeDrop(System.Windows.IDataObject data) => TakeDropInto(data, null);

    internal static void TakeDropInto(System.Windows.IDataObject data, string? folder)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    foreach (string path in paths)
                    {
                        if (string.IsNullOrWhiteSpace(path))
                            continue;
                        if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) && ShelfFiles.IsInside(folder))
                            PutInFolder(path, folder);
                        else
                            ShelfFiles.TakeIn(path);
                    }
                }
            }
            catch
            {
                // файл занят
            }

            if (!string.IsNullOrWhiteSpace(folder))
                FolderPeekService.Forget(folder);
            Application.Current?.Dispatcher.BeginInvoke(() => Reload(force: true));
        });
    }

    static void PutInFolder(string source, string folder)
    {
        source = source.Trim().Trim('"');
        if (source.Length == 0)
            return;
        if (ShelfFiles.IsInside(source))
        {
            string name = Path.GetFileName(source.TrimEnd('\\', '/'));
            string dest = UniqueInside(Path.Combine(folder, name));
            if (Directory.Exists(source))
                Directory.Move(source, dest);
            else if (File.Exists(source))
                File.Move(source, dest);
            return;
        }

        if (!ShelfFiles.TakeIn(source))
            return;
        string landed = Path.Combine(ShelfFiles.DirectoryPath, Path.GetFileName(source.TrimEnd('\\', '/')));
        if (!File.Exists(landed) && !Directory.Exists(landed))
            return;
        string into = UniqueInside(Path.Combine(folder, Path.GetFileName(landed)));
        if (Directory.Exists(landed))
            Directory.Move(landed, into);
        else
            File.Move(landed, into);
    }

    static string UniqueInside(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return path;
        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
            return path;
        string name = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 2; i < 1000; i++)
        {
            string candidate = Path.Combine(dir, name + " (" + i + ")" + ext);
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
                return candidate;
        }

        return path;
    }

    internal static void DragOut(FrameworkElement host, ShelfEntry entry)
    {
        if (entry.Ghost || string.IsNullOrWhiteSpace(entry.Launch))
            return;
        if (!File.Exists(entry.Launch) && !Directory.Exists(entry.Launch))
            return;
        var data = new System.Windows.DataObject();
        data.SetData(DataFormats.FileDrop, new[] { entry.Launch });
        ShelfFiles.BeginDrag(new[] { entry.Launch });
        try { DragDrop.DoDragDrop(host, data, DragDropEffects.Move | DragDropEffects.Copy); }
        finally
        {
            ShelfFiles.EndDrag();
            Reload(force: true);
        }
    }

    internal static void ReturnItem(ShelfEntry entry)
    {
        _ = Task.Run(() =>
        {
            try
            {
                if (entry.Ghost)
                    ShelfFiles.ReturnGhost(entry.Clsid);
                else if (ShelfFiles.IsInside(entry.Launch))
                    ShelfFiles.ReturnToDesktop(entry.Launch);
            }
            catch
            {
                Application.Current?.Dispatcher.BeginInvoke(() => DesktopIcons.Toast("Не удалось вернуть на стол"));
            }

            Application.Current?.Dispatcher.BeginInvoke(() => Reload(force: true));
        });
    }

    static void StartWatch()
    {
        if (_watcher != null)
            return;
        try
        {
            _watcher = new FileSystemWatcher(ShelfFiles.DirectoryPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler ping = (_, _) =>
            {
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _watch.Stop();
                    _watch.Start();
                });
            };
            _watcher.Created += ping;
            _watcher.Deleted += ping;
            _watcher.Renamed += (_, _) => ping(null!, null!);
        }
        catch
        {
            // список обновится при следующем открытии
        }
    }

    static void StoreOpen(bool open)
    {
        var prefs = ShelfFiles.LoadPrefs();
        prefs.Open = open;
        ShelfFiles.SavePrefs(prefs);
    }

    static void Sink(Window? window)
    {
        if (window == null || !window.IsVisible)
            return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
            DeskLayer.Restack(hwnd, ShelfFiles.CurrentLook().Above);
    }

    internal static void StyleTool(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        DeskLayer.Own(hwnd);
        const int gwl = -20;
        const int tool = 0x00000080;
        const int noactivate = 0x08000000;
        int style = GetWindowLong(hwnd, gwl);
        SetWindowLong(hwnd, gwl, style | tool | noactivate);
        RenderOptions.SetBitmapScalingMode(window, BitmapScalingMode.LowQuality);
    }

    internal static Border MakeOrb(double size, ImageSource? icon, string glyph, bool lit)
    {
        var ring = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            Background = lit ? Ink : InkSoft,
            BorderBrush = lit ? RingLit : RingDim,
            BorderThickness = new Thickness(lit ? 1.6 : 1),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true
        };
        var grid = new Grid();
        grid.Children.Add(new Ellipse
        {
            Width = size - 8,
            Height = size - 8,
            Fill = Glow,
            IsHitTestVisible = false
        });
        if (icon != null)
        {
            int edge = (int)Math.Round(size - 10);
            var image = new Image
            {
                Source = icon,
                Width = edge,
                Height = edge,
                Stretch = Stretch.UniformToFill,
                Clip = ClipOf(edge),
                IsHitTestVisible = false
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
            grid.Children.Add(image);
        }
        else
        {
            bool letters = glyph.Length > 1 || glyph == "T";
            grid.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = letters ? UiFont : GlyphFont,
                FontWeight = letters ? FontWeights.SemiBold : FontWeights.Normal,
                FontSize = letters ? size * (glyph.Length > 3 ? 0.22 : 0.30) : size * 0.38,
                Foreground = GlyphInk,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                IsHitTestVisible = false
            });
        }

        ring.Child = grid;
        return ring;
    }

    internal static EllipseGeometry ClipOf(int edge)
    {
        if (Clips.TryGetValue(edge, out var hit))
            return hit;
        var made = new EllipseGeometry(new Rect(0, 0, edge, edge));
        made.Freeze();
        Clips[edge] = made;
        return made;
    }

    internal static SolidColorBrush LabelBrush => Label;
    internal static SolidColorBrush RingLitBrush => RingLit;
    internal static SolidColorBrush RingDimBrush => RingDim;
    internal static SolidColorBrush InkBrush => Ink;
    internal static SolidColorBrush InkSoftBrush => InkSoft;
    internal static SolidColorBrush PlateBrush => Plate;
    internal static SolidColorBrush VineBrush => VineInk;

    internal static ShelfEntry? SampleOf(string kind)
    {
        if (kind is not ("image" or "gif"))
            return null;
        if (!_groups.TryGetValue(kind, out var list) || list.Count == 0)
            return null;
        return list[0];
    }

    static bool CursorNear(int pad) =>
        Hits(_fan, pad) || Hits(_peek, pad) || Hits(_left, 10) || Hits(_bottom, 10) || Hits(_bin, 10);

    static bool CursorNearPeek() => Hits(_peek, 14) || Hits(_fan, 10);

    static bool Hits(Window? window, int pad)
    {
        if (window is not { IsVisible: true })
            return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT box))
            return false;
        var p = System.Windows.Forms.Cursor.Position;
        return p.X >= box.L - pad && p.X <= box.R + pad && p.Y >= box.T - pad && p.Y <= box.B + pad;
    }

    static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int L, T, R, B;
    }

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
}

sealed class ShelfDockWindow : Window
{
    readonly bool _vertical;
    readonly StackPanel _stack;
    readonly Canvas _arc;
    readonly System.Windows.Shapes.Path _vineBack;
    readonly System.Windows.Shapes.Path _vine;
    readonly Grid _rail;
    string? _track;

    public ShelfDockWindow(bool vertical)
    {
        _vertical = vertical;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = null;
        Topmost = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Margin = new Thickness(6, 4, 6, 4)
        };
        _vineBack = new System.Windows.Shapes.Path
        {
            Stroke = ShelfDock.InkBrush,
            StrokeThickness = 4.6,
            IsHitTestVisible = false
        };
        _vine = new System.Windows.Shapes.Path
        {
            Stroke = ShelfDock.VineBrush,
            StrokeThickness = 2.2,
            IsHitTestVisible = false
        };
        _rail = new Grid();
        _rail.Children.Add(_vineBack);
        _rail.Children.Add(_vine);
        _rail.Children.Add(_stack);
        _arc = new Canvas { Margin = new Thickness(4) };
        Content = vertical ? _rail : _arc;
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            ShelfDock.TakeDrop(e.Data);
            e.Handled = true;
        };
        MouseLeave += (_, _) =>
        {
            _track = null;
            DimAll();
            ShelfDock.ArmHide();
        };
        MouseEnter += (_, _) => ShelfDock.KeepFan();
        MouseMove += OnTrackHover;
        PreviewMouseWheel += (_, e) =>
        {
            if (_vertical)
                ShelfDock.WheelFolders(e.Delta);
            else
                ShelfDock.WheelFan(e.Delta);
            e.Handled = true;
        };
        SourceInitialized += (_, _) => ShelfDock.StyleTool(this);
    }

    public void Fit()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        SizeToContent = SizeToContent.Manual;
        Width = Math.Max(52, ActualWidth);
        Height = Math.Max(52, ActualHeight);
        if (_vertical)
        {
            double mid = Math.Max(48, ActualHeight / 2);
            var fig = new PathFigure { StartPoint = new Point(28, 24), IsClosed = false };
            fig.Segments.Add(new QuadraticBezierSegment(new Point(36, mid), new Point(28, Math.Max(36, ActualHeight - 30)), true));
            var geo = new PathGeometry();
            geo.Figures.Add(fig);
            geo.Freeze();
            _vine.Data = geo;
            _vineBack.Data = geo;
            var vineVis = _stack.Children.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _vine.Visibility = vineVis;
            _vineBack.Visibility = vineVis;
        }
    }

    public void PaintFolders(IReadOnlyList<ShelfEntry> folders, int at)
    {
        _stack.Children.Clear();
        var shown = folders.Skip(at).Take(8).ToList();
        if (shown.Count == 0)
        {
            var empty = ShelfDock.MakeOrb(42, null, "\uE8B7", false);
            empty.MouseLeftButtonUp += (_, _) => ShelfDock.OpenFolderRail();
            _stack.Children.Add(Wrap(empty, "Папки", 68));
            return;
        }

        foreach (var folder in shown)
        {
            var orb = ShelfDock.MakeOrb(42, null, "\uE8B7", false);
            orb.Tag = folder;
            BindFolder(orb, folder);
            var box = Wrap(orb, folder.Name, 68);
            box.Tag = folder;
            box.MouseEnter += (_, _) =>
            {
                Lit(orb, true);
                if (orb.Tag is ShelfEntry entry)
                    ShelfDock.HoverFolder(entry, ScreenCenter(orb));
            };
            box.MouseLeave += (_, _) => Lit(orb, false);
            _stack.Children.Add(box);
        }
    }

    public void PaintTypes(IReadOnlyList<(string Kind, int Count)> types, IReadOnlyList<ShelfEntry> ghosts)
    {
        _arc.Children.Clear();
        var cells = new List<FrameworkElement>();
        if (types.Count == 0 && ghosts.Count == 0)
        {
            var empty = ShelfDock.MakeOrb(46, null, "\uE8B7", false);
            cells.Add(Wrap(empty, "Полка", 74));
        }

        foreach (var (kind, count) in types)
        {
            var orb = ShelfDock.MakeOrb(46, null, ShelfKind.Glyph(kind), false);
            orb.Tag = kind;
            if (ShelfDock.SampleOf(kind) is { } sample)
                LoadPhoto(orb, sample);
            var box = Wrap(orb, ShelfKind.Title(kind), 74);
            box.Tag = kind;
            box.MouseEnter += (_, _) =>
            {
                Lit(orb, true);
                if (orb.Tag is string id)
                    ShelfDock.HoverType(id, ScreenCenter(orb));
            };
            box.MouseLeave += (_, _) => Lit(orb, false);
            cells.Add(box);
        }

        foreach (var ghost in ghosts)
        {
            var orb = ShelfDock.MakeOrb(46, null, "\uE74D", false);
            orb.Tag = ghost;
            orb.MouseLeftButtonUp += (_, _) =>
            {
                if (orb.Tag is ShelfEntry entry)
                    ShelfDock.Open(entry);
            };
            var box = Wrap(orb, ghost.Name, 74);
            cells.Add(box);
            LoadIcon(orb, ghost);
        }

        PlaceArc(cells);
    }

    void OnTrackHover(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShelfDock.KeepFan();
        if (_vertical)
        {
            foreach (var child in _stack.Children)
            {
                if (child is not FrameworkElement box || box.Tag is not ShelfEntry folder)
                    continue;
                if (!Contains(box, e))
                    continue;
                if (string.Equals(_track, folder.Launch, StringComparison.OrdinalIgnoreCase))
                    return;
                _track = folder.Launch;
                DimAll();
                if (OrbOf(box) is Border orb)
                    Lit(orb, true);
                ShelfDock.HoverFolder(folder, ScreenCenter(box));
                return;
            }

            _track = null;
            DimAll();
            return;
        }

        foreach (var child in _arc.Children)
        {
            if (child is not FrameworkElement box || box.Tag is not string kind)
                continue;
            if (!Contains(box, e))
                continue;
            if (string.Equals(_track, kind, StringComparison.OrdinalIgnoreCase))
                return;
            _track = kind;
            DimAll();
            if (OrbOf(box) is Border orb)
                Lit(orb, true);
            ShelfDock.HoverType(kind, ScreenCenter(box));
            return;
        }

        _track = null;
        DimAll();
    }

    public void ClearLit()
    {
        _track = null;
        DimAll();
    }

    void DimAll()
    {
        var host = _vertical ? (Panel)_stack : _arc;
        foreach (var child in host.Children)
        {
            if (child is FrameworkElement box && OrbOf(box) is Border orb)
                Lit(orb, false);
        }
    }

    static Border? OrbOf(FrameworkElement box) =>
        box is Panel panel && panel.Children.Count > 0 ? panel.Children[0] as Border : box as Border;

    static bool Contains(FrameworkElement box, System.Windows.Input.MouseEventArgs e)
    {
        Point p = e.GetPosition(box);
        return p.X >= 0 && p.Y >= 0 && p.X <= box.ActualWidth && p.Y <= box.ActualHeight;
    }

    void PlaceArc(List<FrameworkElement> cells)
    {
        int n = cells.Count;
        const double step = 76;
        const double amp = 14;
        double width = Math.Max(84, n * step + 10);
        double height = 108;
        _arc.Width = width;
        _arc.Height = height;
        for (int i = 0; i < n; i++)
        {
            double t = n == 1 ? 0.5 : i / (double)(n - 1);
            double x = 4 + i * step;
            double y = amp * (1 - 4 * (t - 0.5) * (t - 0.5));
            Canvas.SetLeft(cells[i], x);
            Canvas.SetTop(cells[i], y);
            _arc.Children.Add(cells[i]);
        }
    }

    static void BindFolder(Border orb, ShelfEntry folder)
    {
        orb.AllowDrop = true;
        orb.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        orb.Drop += (_, e) =>
        {
            ShelfDock.TakeDropInto(e.Data, folder.Launch);
            e.Handled = true;
        };
        orb.MouseLeftButtonUp += (_, _) => ShelfDock.Open(folder);
        orb.MouseRightButtonUp += (_, e) =>
        {
            ShelfDock.ReturnItem(folder);
            e.Handled = true;
        };
    }

    static void Lit(Border orb, bool on)
    {
        orb.BorderBrush = on ? ShelfDock.RingLitBrush : ShelfDock.RingDimBrush;
        orb.Background = on ? ShelfDock.InkBrush : ShelfDock.InkSoftBrush;
        orb.BorderThickness = new Thickness(on ? 1.8 : 1.1);
    }

    static System.Drawing.Point ScreenCenter(FrameworkElement orb)
    {
        var p = orb.PointToScreen(new Point(Math.Max(1, orb.ActualWidth) / 2, Math.Max(1, orb.ActualHeight) / 2));
        return new System.Drawing.Point((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    static void LoadIcon(Border orb, ShelfEntry entry) => LoadThumb(orb, entry, photo: false);

    static void LoadPhoto(Border orb, ShelfEntry entry) => LoadThumb(orb, entry, photo: true);

    static void LoadThumb(Border orb, ShelfEntry entry, bool photo)
    {
        string path = entry.Launch;
        if (ShelfThumb.TryGetCached(path, photo, 48, out var cached) && cached != null)
        {
            PaintIcon(orb, cached, photo);
            return;
        }

        _ = Task.Run(() =>
        {
            var icon = ShelfThumb.Get(path, photo, 48);
            if (icon == null)
                return;
            Application.Current?.Dispatcher.BeginInvoke(() => PaintIcon(orb, icon, photo));
        });
    }

    static void PaintIcon(Border orb, ImageSource icon, bool photo)
    {
        if (orb.Child is not Grid grid)
            return;
        int edge = (int)Math.Round(orb.Width - 10);
        grid.Children.Clear();
        var image = new Image
        {
            Source = icon,
            Width = edge,
            Height = edge,
            Stretch = photo ? Stretch.UniformToFill : Stretch.Uniform,
            Clip = ShelfDock.ClipOf(edge),
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
        grid.Children.Add(image);
    }

    static StackPanel Wrap(Border orb, string name, double width)
    {
        var box = new StackPanel
        {
            Margin = new Thickness(4, 2, 4, 2),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Width = width
        };
        box.Children.Add(orb);
        orb.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        box.Children.Add(new Border
        {
            Background = ShelfDock.PlateBrush,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = name,
                FontSize = 11,
                Foreground = ShelfDock.LabelBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                MaxWidth = width - 8,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false
            }
        });
        return box;
    }
}

sealed class ShelfFanWindow : Window
{
    readonly Canvas _canvas;
    string? _track;

    public ShelfFanWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = null;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _canvas = new Canvas { Background = null };
        Content = _canvas;
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += (_, e) =>
        {
            ShelfDock.TakeDrop(e.Data);
            e.Handled = true;
        };
        MouseEnter += (_, _) => ShelfDock.KeepFan();
        MouseLeave += (_, _) => ShelfDock.ArmHide();
        MouseMove += OnTrack;
        PreviewMouseWheel += (_, e) =>
        {
            ShelfDock.WheelFan(e.Delta);
            e.Handled = true;
        };
        SourceInitialized += (_, _) => ShelfDock.StyleTool(this);
    }

    void OnTrack(object sender, System.Windows.Input.MouseEventArgs e)
    {
        ShelfDock.KeepFan();
        foreach (var child in _canvas.Children)
        {
            if (child is not FrameworkElement box)
                continue;
            Border? orb = box is Panel panel && panel.Children.Count > 0 ? panel.Children[0] as Border : box as Border;
            if (orb?.Tag is not ShelfEntry entry)
                continue;
            Point p = e.GetPosition(box);
            if (p.X < 0 || p.Y < 0 || p.X > box.ActualWidth || p.Y > box.ActualHeight)
                continue;
            if (string.Equals(_track, entry.Launch, StringComparison.OrdinalIgnoreCase))
                return;
            _track = entry.Launch;
            DimFan(orb);
            orb.BorderBrush = ShelfDock.RingLitBrush;
            ShelfDock.AskPeek(entry, ScreenCenter(orb));
            return;
        }

        _track = null;
        DimFan(null);
        ShelfDock.HidePeekSoon();
    }

    void DimFan(Border? keep)
    {
        foreach (var child in _canvas.Children)
        {
            if (child is not Panel panel || panel.Children.Count == 0)
                continue;
            if (panel.Children[0] is not Border orb || ReferenceEquals(orb, keep))
                continue;
            orb.BorderBrush = ShelfDock.RingDimBrush;
        }
    }

    public void Fit()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        SizeToContent = SizeToContent.Manual;
        Width = Math.Max(80, ActualWidth);
        Height = Math.Max(64, ActualHeight);
    }

    public void ShowWait(bool bloomRight)
    {
        _canvas.Children.Clear();
        var orb = ShelfDock.MakeOrb(46, null, "\uE8B7", true);
        var box = new StackPanel { Width = 68, Background = Brushes.Transparent };
        box.Children.Add(orb);
        box.Children.Add(Caption("Смотрю", 68));
        Canvas.SetLeft(box, bloomRight ? 28 : 16);
        Canvas.SetTop(box, 8);
        _canvas.Children.Add(box);
        _canvas.Width = 100;
        _canvas.Height = 78;
    }

    public void ShowItems(IReadOnlyList<ShelfEntry> items, bool folderMode, int page, int total, bool bloomRight)
    {
        _track = null;
        _canvas.Children.Clear();
        if (items.Count == 0)
        {
            var empty = ShelfDock.MakeOrb(46, null, "\uE8B7", false);
            var box = new StackPanel { Width = 68, Background = Brushes.Transparent };
            box.Children.Add(empty);
            box.Children.Add(Caption("Пусто", 68));
            Canvas.SetLeft(box, 12);
            Canvas.SetTop(box, 8);
            _canvas.Children.Add(box);
            _canvas.Width = 92;
            _canvas.Height = 78;
            return;
        }

        int n = items.Count;
        var plan = ShelfFanMath.Plan(n, bloomRight);
        _canvas.Width = plan.Width;
        _canvas.Height = plan.Height;

        for (int i = 0; i < n; i++)
        {
            var entry = items[i];
            Point spot = ShelfFanMath.Spot(i, n, plan);
            double x = spot.X;
            double y = spot.Y;

            bool nested = folderMode;
            string glyph = nested ? "\uE8B7" : ShelfKind.Glyph(ShelfKind.OfName(entry.Name, entry.Photo));
            var orb = ShelfDock.MakeOrb(52, null, glyph, false);
            orb.Tag = entry;
            Point press = default;
            bool dragged = false;
            orb.MouseEnter += (_, _) =>
            {
                orb.BorderBrush = ShelfDock.RingLitBrush;
                if (orb.Tag is ShelfEntry item)
                    ShelfDock.AskPeek(item, ScreenCenter(orb));
            };
            orb.MouseLeave += (_, _) =>
            {
                orb.BorderBrush = ShelfDock.RingDimBrush;
                ShelfDock.HidePeekSoon();
            };
            orb.MouseLeftButtonDown += (_, e) =>
            {
                press = e.GetPosition(orb);
                dragged = false;
            };
            orb.MouseMove += (_, e) =>
            {
                if (dragged || e.LeftButton != MouseButtonState.Pressed || orb.Tag is not ShelfEntry item)
                    return;
                Point now = e.GetPosition(orb);
                if (Math.Abs(now.X - press.X) + Math.Abs(now.Y - press.Y) < 10)
                    return;
                dragged = true;
                ShelfDock.DragOut(orb, item);
            };
            orb.MouseLeftButtonUp += (_, _) =>
            {
                if (dragged || orb.Tag is not ShelfEntry item)
                    return;
                if (folderMode)
                    ShelfDock.HoverFolder(item, ScreenCenter(orb));
                else
                    ShelfDock.Open(item);
            };
            orb.MouseRightButtonUp += (_, e) =>
            {
                if (orb.Tag is ShelfEntry item && ShelfFiles.IsInside(item.Launch))
                    ShelfDock.ReturnItem(item);
                e.Handled = true;
            };
            orb.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            var box = new StackPanel { Width = ShelfFanMath.Box, Background = Brushes.Transparent };
            box.Children.Add(orb);
            box.Children.Add(Caption(entry.Name, ShelfFanMath.Box));
            Canvas.SetLeft(box, x);
            Canvas.SetTop(box, y);
            _canvas.Children.Add(box);
            Load(orb, entry);
        }

        if (total > items.Count)
        {
            var more = Caption("Колесо листает", 110);
            Canvas.SetLeft(more, plan.Width / 2 - 46);
            Canvas.SetTop(more, bloomRight ? Math.Max(4, plan.Cy - plan.Radius - 28) : 4);
            _canvas.Children.Add(more);
        }
    }

    static System.Drawing.Point ScreenCenter(FrameworkElement orb)
    {
        try
        {
            var p = orb.PointToScreen(new Point(Math.Max(1, orb.ActualWidth) / 2, Math.Max(1, orb.ActualHeight) / 2));
            return new System.Drawing.Point((int)Math.Round(p.X), (int)Math.Round(p.Y));
        }
        catch
        {
            return System.Windows.Forms.Cursor.Position;
        }
    }

    static void Load(Border orb, ShelfEntry entry)
    {
        string path = entry.Launch;
        string kind = ShelfKind.OfName(entry.Name);
        bool photo = entry.Photo || kind is "image" or "gif";
        if (ShelfThumb.TryGetCached(path, photo, 56, out var cached) && cached != null)
        {
            Paint(orb, cached, photo);
            return;
        }

        _ = Task.Run(() =>
        {
            var icon = ShelfThumb.Get(path, photo, 56);
            if (icon == null)
                return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (orb.Tag is ShelfEntry live && string.Equals(live.Launch, path, StringComparison.OrdinalIgnoreCase))
                    Paint(orb, icon, photo);
            });
        });
    }

    static void Paint(Border orb, ImageSource icon, bool photo)
    {
        if (orb.Child is not Grid grid)
            return;
        grid.Children.Clear();
        var image = new Image
        {
            Source = icon,
            Width = 42,
            Height = 42,
            Stretch = photo ? Stretch.UniformToFill : Stretch.Uniform,
            Clip = ShelfDock.ClipOf(42),
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.LowQuality);
        grid.Children.Add(image);
    }

    static Border Caption(string name, double width) => new()
    {
        Background = ShelfDock.PlateBrush,
        CornerRadius = new CornerRadius(7),
        Padding = new Thickness(5, 1, 5, 1),
        Margin = new Thickness(0, 3, 0, 0),
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        Child = new TextBlock
        {
            Text = name,
            FontSize = 10,
            Foreground = ShelfDock.LabelBrush,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Max(24, width - 8),
            IsHitTestVisible = false
        }
    };
}

sealed class ShelfPeekWindow : Window
{
    readonly Image _image;
    readonly TextBlock _text;
    readonly TextBlock _title;
    readonly Border _disk;
    int _gen;

    public ShelfPeekWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = null;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        _image = new Image
        {
            Width = 148,
            Height = 148,
            Stretch = Stretch.UniformToFill,
            Clip = ShelfDock.ClipOf(148),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.LowQuality);
        _text = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 9,
            Foreground = ShelfDock.LabelBrush,
            TextWrapping = TextWrapping.Wrap,
            Width = 118,
            MaxHeight = 118,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        _title = new TextBlock
        {
            FontSize = 11,
            Foreground = ShelfDock.LabelBrush,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 168,
            Margin = new Thickness(0, 6, 0, 0)
        };
        var inner = new Grid { Width = 148, Height = 148, Clip = ShelfDock.ClipOf(148) };
        inner.Children.Add(_image);
        inner.Children.Add(_text);
        _disk = new Border
        {
            Width = 164,
            Height = 164,
            CornerRadius = new CornerRadius(82),
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x12, 0x0E, 0x0C)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xCC, 0xF0, 0xE0, 0xC8)),
            BorderThickness = new Thickness(1.4),
            Child = inner
        };
        ((SolidColorBrush)_disk.Background).Freeze();
        ((SolidColorBrush)_disk.BorderBrush).Freeze();
        var stack = new StackPanel { Margin = new Thickness(8) };
        stack.Children.Add(_disk);
        stack.Children.Add(_title);
        Content = stack;
        MouseEnter += (_, _) => ShelfDock.KeepFan();
        MouseLeave += (_, _) => ShelfDock.ArmHide();
        SourceInitialized += (_, _) => ShelfDock.StyleTool(this);
    }

    public void Fit()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        SizeToContent = SizeToContent.Manual;
        Width = Math.Max(120, ActualWidth);
        Height = Math.Max(80, ActualHeight);
    }

    public void ShowFor(ShelfEntry entry)
    {
        int gen = ++_gen;
        _title.Text = entry.Name;
        _image.Visibility = Visibility.Collapsed;
        _image.Source = null;
        _text.Visibility = Visibility.Collapsed;
        string kind = ShelfKind.OfName(entry.Name, entry.Photo);
        string path = entry.Launch;
        if (kind is "image" or "gif" or "video")
        {
            _image.Visibility = Visibility.Visible;
            bool photo = kind is "image" or "gif";
            if (ShelfThumb.TryGetCached(path, photo, 148, out var cached) && cached != null)
            {
                _image.Source = cached;
                return;
            }

            _ = Task.Run(() =>
            {
                var icon = ShelfThumb.Get(path, photo, 148);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (gen == _gen)
                        _image.Source = icon;
                });
            });
            return;
        }

        if (kind is "yaml" or "text")
        {
            _text.Visibility = Visibility.Visible;
            _text.Text = "Читаю";
            _ = Task.Run(() =>
            {
                string? head = ShelfThumb.ReadHead(path);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (gen == _gen)
                        _text.Text = string.IsNullOrWhiteSpace(head) ? "Пусто или не текст" : head;
                });
            });
            return;
        }

        _text.Visibility = Visibility.Visible;
        _text.Text = "Смотрю";
        _ = Task.Run(() =>
        {
            string body;
            try
            {
                if (Directory.Exists(path))
                {
                    IReadOnlyList<FolderPeekEntry> items = FolderPeekService.TryTakeCached(path, 8, out var cached)
                        ? cached
                        : FolderPeekService.List(path, 8);
                    body = items.Count == 0 ? "Папка пустая" : string.Join('\n', items.Select(item => item.Name));
                }
                else
                    body = kind == "music" ? "Музыка. Кликни, чтобы открыть." : "Кликни, чтобы открыть.";
            }
            catch
            {
                body = "Не открыть";
            }

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (gen == _gen)
                    _text.Text = body;
            });
        });
    }
}

static class ShelfFanMath
{
    public const double Box = 74;
    public const double Orb = 52;

    public readonly record struct Layout(double Width, double Height, double Cx, double Cy, double Start, double Sweep, double Radius);

    public static Layout Plan(int n, bool bloomRight)
    {
        n = Math.Max(1, n);
        if (bloomRight)
        {
            double sweep = n == 1 ? 0 : Math.Min(148, 78 + n * 10);
            double start = -sweep / 2;
            double radius = Radius(n, sweep);
            double width = 38 + radius + Box + 16;
            double half = sweep * Math.PI / 360.0;
            double span = n <= 1 ? 36 : radius * Math.Sin(half);
            double height = Math.Max(118, span * 2 + Box + 28);
            return new Layout(width, height, 28, height / 2, start, sweep, radius);
        }

        double upSweep = n == 1 ? 0 : Math.Min(168, 72 + n * 14);
        double upStart = 270 - upSweep / 2;
        double upRadius = Radius(n, upSweep);
        double upWidth = Math.Max(168, upRadius * 2 + Box + 28);
        double upHeight = upRadius + Box + 42;
        return new Layout(upWidth, upHeight, upWidth / 2, upHeight - 30, upStart, upSweep, upRadius);
    }

    public static Point Spot(int i, int n, Layout plan)
    {
        if (n <= 1)
        {
            if (plan.Start == 0 && plan.Sweep == 0 && plan.Cx < 40)
                return new Point(42, plan.Cy - 36);
            return new Point(plan.Cx - Box / 2, 14);
        }

        double t = i / (double)(n - 1);
        double deg = plan.Start + plan.Sweep * t;
        double rad = deg * Math.PI / 180.0;
        double x = plan.Cx + Math.Cos(rad) * plan.Radius - Box / 2;
        double y = plan.Cy + Math.Sin(rad) * plan.Radius - Orb / 2;
        return new Point(x, y);
    }

    static double Radius(int n, double sweepDeg)
    {
        if (n <= 1)
            return 0;
        double step = sweepDeg * Math.PI / 180.0 / (n - 1);
        double need = 78 / Math.Max(0.12, 2 * Math.Sin(step / 2));
        return Math.Clamp(need, 82, 196);
    }

    public static void SelfCheck()
    {
        var up = Plan(5, bloomRight: false);
        var mid = Spot(2, 5, up);
        if (mid.Y + Orb / 2 >= up.Cy - 8)
            throw new InvalidOperationException("веер типов должен раскрываться вверх");
        var left = Spot(0, 5, up);
        var right = Spot(4, 5, up);
        if (Dist(left, mid) < 70 || Dist(mid, right) < 70)
            throw new InvalidOperationException("круги веера типов налезают друг на друга");

        var side = Plan(5, bloomRight: true);
        var sideMid = Spot(2, 5, side);
        if (sideMid.X <= side.Cx)
            throw new InvalidOperationException("веер папки должен раскрываться вправо");
        if (Dist(Spot(0, 5, side), sideMid) < 70)
            throw new InvalidOperationException("круги веера папки налезают друг на друга");
        var many = Plan(7, bloomRight: false);
        if (Dist(Spot(0, 7, many), Spot(1, 7, many)) < 70)
            throw new InvalidOperationException("плотный веер налезает сам на себя");
        var two = Plan(2, bloomRight: true);
        if (two.Height > 240)
            throw new InvalidOperationException("веер из двух файлов слишком высокий");
        if (Dist(Spot(0, 2, two), Spot(1, 2, two)) < 70)
            throw new InvalidOperationException("два круга папки налезают друг на друга");
        if (Spot(0, 2, two).X <= two.Cx || Spot(1, 2, two).X <= two.Cx)
            throw new InvalidOperationException("два круга папки должны стоять справа");
    }

    static double Dist(Point a, Point b)
    {
        double dx = (a.X + Box / 2) - (b.X + Box / 2);
        double dy = (a.Y + Orb / 2) - (b.Y + Orb / 2);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

sealed class ShelfBinWindow : Window
{
    public ShelfBinWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = null;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        var orb = ShelfDock.MakeOrb(46, null, "\uE74D", false);
        orb.MouseLeftButtonUp += (_, _) =>
        {
            _ = Task.Run(() =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose();
                }
                catch
                {
                    Application.Current?.Dispatcher.BeginInvoke(() => DesktopIcons.Toast("Корзина не открылась"));
                }
            });
        };
        var box = new StackPanel
        {
            Margin = new Thickness(6, 4, 6, 4),
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            Width = 56
        };
        box.Children.Add(orb);
        box.Children.Add(new Border
        {
            Background = ShelfDock.PlateBrush,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = "Корзина",
                FontSize = 10,
                Foreground = ShelfDock.LabelBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false
            }
        });
        Content = box;
        SourceInitialized += (_, _) => ShelfDock.StyleTool(this);
    }

    public void Fit()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        UpdateLayout();
        SizeToContent = SizeToContent.Manual;
        Width = Math.Max(52, ActualWidth);
        Height = Math.Max(52, ActualHeight);
    }
}
