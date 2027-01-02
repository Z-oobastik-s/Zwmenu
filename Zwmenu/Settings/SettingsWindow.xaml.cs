using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.CoreAudioApi;
using Zwmenu.Models;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow: Window
{
    private readonly ObservableCollection<MenuAction> _items = new();
    private ICollectionView? _itemView;
    private string _itemQuery = "";
    private MenuAction? _selected;
    private bool _suspend;
    private bool _dirty;
    private string? _assignWhich;

    public string ConfigPath => MenuStore.FilePath;

    public event EventHandler? Saved;

    public SettingsWindow()
    {
        // Пока грузится XAML, ComboBox шлёт SelectionChanged: Edited/ChildList ещё null.
        _suspend = true;
        InitializeComponent();
        TemplateTheme.ApplyChrome(this);
        AppChrome.ApplyWindowIcon(this);
        TrayPaint.HideBars(this);
        RootGrid.Background = ForgeChrome.PanelWash();
        var mark = ForgeChrome.Mark();
        if (mark != null)
            MarkHost.Child = new System.Windows.Controls.Image { Source = mark, Stretch = Stretch.UniformToFill };
        _itemView = CollectionViewSource.GetDefaultView(_items);
        _itemView.Filter = ItemVisible;
        ItemList.ItemsSource = _itemView;
        BuildPickers();
        LoadFromDisk();
        AutostartBox.IsChecked = AutostartService.IsEnabled();
        AppearanceStore.Reload();
        FillMiddleClickModeCombo();
        FillDictation();
        InitRingLooks();
        InitUiSkins();
        InitFlyoutLooks();
        FillScreenshot();
        FillTranslateHotkey();
        FillShelf();
        FillBootSound();
        FillPet();
        HookWorld();
        FillSeat();
        _suspend = false;
        ShowPage("wheel");
        SourceInitialized += (_, _) => OpenMaximized();
        PreviewKeyDown += OnSettingsPreviewKeyDown;
        PreviewMouseDown += OnSettingsPreviewMouseDown;
        PreviewMouseWheel += OnSettingsPreviewMouseWheel;
        SizeChanged += (_, _) => FitDensePages();
        Loaded += (_, _) =>
        {
            HookComboWrap(this);
            FitDensePages();
        };
    }

    private void OpenMaximized()
    {
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget != null)
        {
            var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            var corner = src.CompositionTarget.TransformFromDevice.Transform(
                new System.Windows.Point(area.Left + 24, area.Top + 24));
            WindowState = WindowState.Normal;
            Left = corner.X;
            Top = corner.Y;
        }

        WindowState = WindowState.Maximized;
    }

    private void OnNavWheel(object sender, RoutedEventArgs e) => ShowPage("wheel");

    private void OnNavLook(object sender, RoutedEventArgs e) => ShowPage("look");

    private void OnNavRun(object sender, RoutedEventArgs e) => ShowPage("run");

    private void OnNavDictation(object sender, RoutedEventArgs e) => ShowPage("dictation");

    private void OnNavShot(object sender, RoutedEventArgs e) => ShowPage("shot");

    private void OnNavShelf(object sender, RoutedEventArgs e) => ShowPage("shelf");

    private void OnNavSound(object sender, RoutedEventArgs e) => ShowPage("sound");

    private void OnNavPet(object sender, RoutedEventArgs e) => ShowPage("pet");

    private void OnNavWorld(object sender, RoutedEventArgs e) => ShowPage("world");

    private void OnNavSeat(object sender, RoutedEventArgs e) => ShowPage("seat");

    private void ShowPage(string page)
    {
        if (_assignWhich is "shot" or "clip" && page != "shot")
            StopHotkeyAssign();
        else if (_assignWhich == "translate" && page != "run")
            StopHotkeyAssign();
        else if (_assignWhich == "dictation" && page != "dictation")
            StopHotkeyAssign();

        PageWheel.Visibility = page == "wheel" ? Visibility.Visible : Visibility.Collapsed;
        PageLook.Visibility = page == "look" ? Visibility.Visible : Visibility.Collapsed;
        PageRun.Visibility = page == "run" ? Visibility.Visible : Visibility.Collapsed;
        PageDictation.Visibility = page == "dictation" ? Visibility.Visible : Visibility.Collapsed;
        PageShot.Visibility = page == "shot" ? Visibility.Visible : Visibility.Collapsed;
        PageShelf.Visibility = page == "shelf" ? Visibility.Visible : Visibility.Collapsed;
        PageSound.Visibility = page == "sound" ? Visibility.Visible : Visibility.Collapsed;
        PagePet.Visibility = page == "pet" ? Visibility.Visible : Visibility.Collapsed;
        PageWorld.Visibility = page == "world" ? Visibility.Visible : Visibility.Collapsed;
        PageSeat.Visibility = page == "seat" ? Visibility.Visible : Visibility.Collapsed;
        _page = page;
        bool wheel = page == "wheel";
        ConfigPathText.Visibility = wheel ? Visibility.Visible : Visibility.Collapsed;
        RevealFileButton.Visibility = wheel ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = wheel ? Visibility.Visible : Visibility.Collapsed;
        FooterStatus.Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xF5, 0xF0, 0xE8));
        if (wheel)
            FooterStatus.Text = _dirty
                ? "Есть несохранённые изменения."
                : "Правки колеса записываются кнопкой «Сохранить».";
        else
            FooterStatus.Text = "";
        SyncFooter();

        PaintNav(NavWheel, page == "wheel");
        PaintNav(NavLook, page == "look");
        PaintNav(NavRun, page == "run");
        PaintNav(NavDictation, page == "dictation");
        PaintNav(NavShot, page == "shot");
        PaintNav(NavShelf, page == "shelf");
        PaintNav(NavSound, page == "sound");
        PaintNav(NavPet, page == "pet");
        PaintNav(NavWorld, page == "world");
        PaintNav(NavSeat, page == "seat");
        if (page == "seat")
            FillSeat();
        SyncWorld();
    }

    private static void PaintNav(Button button, bool on)
    {
        button.Background = new SolidColorBrush(on
            ? Color.FromRgb(0x1E, 0x3A, 0x36)
            : Colors.Transparent);
        button.Foreground = new SolidColorBrush(on
            ? Color.FromRgb(0x6E, 0xE0, 0xC4)
            : Color.FromRgb(0xEC, 0xEF, 0xF3));
        button.BorderBrush = new SolidColorBrush(on
            ? Color.FromArgb(0x66, 0x6E, 0xE0, 0xC4)
            : Colors.Transparent);
        button.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnItemSearchChanged(object sender, TextChangedEventArgs e)
    {
        _itemQuery = ItemSearchBox.Text.Trim();
        bool typing = ItemSearchBox.Text.Length > 0;
        SearchWatermark.Visibility = typing ? Visibility.Collapsed : Visibility.Visible;
        SearchClear.Visibility = typing ? Visibility.Visible : Visibility.Collapsed;
        _itemView?.Refresh();
        bool any = _itemView is { IsEmpty: false };
        SearchEmpty.Visibility = _itemQuery.Length > 0 && !any ? Visibility.Visible : Visibility.Collapsed;
        if (ItemList.SelectedItem == null && any)
            ItemList.SelectedIndex = 0;
    }

    private void OnSearchClear(object sender, RoutedEventArgs e)
    {
        ItemSearchBox.Text = "";
        ItemSearchBox.Focus();
    }

    private bool ItemVisible(object obj) => obj is MenuAction action && ItemMatches(action);

    private bool ItemMatches(MenuAction action)
    {
        if (_itemQuery.Length == 0)
            return true;
        if (FieldHas(action))
            return true;
        foreach (var child in action.Children)
        {
            if (FieldHas(child))
                return true;
        }

        return false;
    }

    private bool FieldHas(MenuAction action) =>
        Contains(action.Label)
        || Contains(action.Description)
        || Contains(action.Value)
        || Contains(action.Role)
        || Contains(action.ExtraLabel);

    private bool Contains(string? text) =>
        !string.IsNullOrEmpty(text)
        && text.Contains(_itemQuery, StringComparison.CurrentCultureIgnoreCase);

    private void OnSettingsPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_assignWhich != "dictation")
            return;
        if (e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2))
            return;

        e.Handled = true;
        byte side = e.ChangedButton == MouseButton.XButton1 ? (byte)1 : (byte)2;
        StopHotkeyAssign();
        SelectDictationSide(side);
    }

    private void OnSettingsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_assignWhich != null)
        {
            e.Handled = true;
            if (e.IsRepeat)
                return;
            if (Keyboard.Modifiers != ModifierKeys.None)
                return;
            if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System)
                return;
            if (e.Key == Key.Escape)
            {
                StopHotkeyAssign();
                return;
            }

            int vk = KeyInterop.VirtualKeyFromKey(e.Key);
            if (!ScreenshotStore.IsAllowedHotkey(vk))
                return;

            string which = _assignWhich;
            StopHotkeyAssign();
            if (which == "clip")
                SelectClipHotkey(vk);
            else if (which == "translate")
                SelectTranslateHotkey(vk);
            else if (which == "dictation")
                SelectDictationHotkey(vk);
            else
                SelectHotkey(vk);
            return;
        }

        if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            e.Handled = true;
            OnSaveClick(this, new RoutedEventArgs());
        }
    }

    private void LoadFromDisk()
    {
        var result = MenuStore.Load(prepareIcons: false);
        _items.Clear();
        foreach (var item in result.Items)
            _items.Add(item.Clone());
        MenuStore.Renumber(_items);
        _dirty = false;
        ItemList.SelectedIndex = _items.Count > 0 ? 0: -1;
        FooterStatus.Text = result.Warning ?? "Правки колеса записываются кнопкой «Сохранить».";
        FooterStatus.Foreground = result.Warning == null
            ? new SolidColorBrush(Color.FromArgb(0xBF, 0xF5, 0xF0, 0xE8))
           : new SolidColorBrush(Color.FromRgb(0xD4, 0xA1, 0x9A));
    }

    private void BuildPickers()
    {
        foreach (var glyph in Catalog.Glyphs)
        {
            var btn = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(0),
                Content = new TextBlock
                {
                    Text = glyph.Glyph,
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 15,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                },
                ToolTip = glyph.Name,
                Tag = glyph.Glyph
            };
            btn.Click += (_, _) =>
            {
                if (Edited == null) return;
                Edited.Glyph = glyph.Glyph;
                MarkDirty();
                RefreshPreview();
            };
            IconHost.Children.Add(btn);
        }

        foreach (var tint in Catalog.Tints)
        {
            var btn = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 4, 4),
                Padding = new Thickness(0),
                ToolTip = tint.Name,
                Tag = tint.Hex,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Content = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(13),
                    Background = (Brush)new BrushConverter().ConvertFromString(tint.Hex)!,
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xF5, 0xF0, 0xE8)),
                    BorderThickness = new Thickness(1)
                }
            };
            btn.Click += (_, _) =>
            {
                if (Edited == null) return;
                Edited.Tint = tint.Hex;
                MarkDirty();
                RefreshPreview();
            };
            TintHost.Children.Add(btn);
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _suspend = true;
        ChildList.SelectedIndex = -1;
        _suspend = false;

        _selected = ItemList.SelectedItem as MenuAction;
        ChildList.ItemsSource = _selected?.Children;
        Editor.IsEnabled = _selected != null;
        PushToForm();
    }

    private MenuAction? Edited => ChildList?.SelectedItem as MenuAction ?? _selected;

    private void OnChildSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        PushToForm();
    }

    private void PushToForm()
    {
        _suspend = true;
        try
        {
            var edited = Edited;
            if (edited == null)
            {
                LabelBox.Text = "";
                DescriptionBox.Text = "";
                PathBox.Text = "";
                ArgsBox.Text = "";
                PlaceText.Text = "Выбери пункт слева";
                PathState.Text = "";
                return;
            }

            LabelBox.Text = edited.Label;
            DescriptionBox.Text = edited.Description;
            PathBox.Text = edited.Value;
            ArgsBox.Text = edited.Arguments;
            if (RunAsAdminBox != null)
                RunAsAdminBox.IsChecked = edited.RunAsAdmin;
            KindBox.SelectedIndex = edited.Kind switch
            {
                ActionKind.None => 0,
                ActionKind.Keys => 2,
                ActionKind.Group => 3,
                _ => 1
            };
            if (GroupLayoutBox != null && _selected != null)
            {
                // Layout всегда от родительской группы, даже когда правим ребёнка.
                GroupLayoutBox.SelectedIndex = _selected.IsProcessGroup ? 2
                   : _selected.IsFoldersGroup ? 1: 0;
            }
            ApplyKindUi(edited.Kind);
            bool child = !ReferenceEquals(edited, _selected);
            bool showChildren = _selected?.Kind == ActionKind.Group;
            if (ChildrenPanel != null)
                ChildrenPanel.Visibility = showChildren ? Visibility.Visible: Visibility.Collapsed;
            if (GroupLayoutPanel != null)
                GroupLayoutPanel.Visibility = showChildren && !child ? Visibility.Visible: Visibility.Collapsed;
            if (ChildEditBanner != null)
            {
                ChildEditBanner.Visibility = child ? Visibility.Visible: Visibility.Collapsed;
                if (child && ChildEditText != null)
                    ChildEditText.Text =
                        $"Пункт «{edited.Label}» внутри «{_selected?.Label}».";
            }
            if (KindBox != null)
                KindBox.IsEnabled = true;
            PlaceText.Text = child
                ? $"Внутри группы «{_selected?.Label}»"
               : edited.Tag == 0
                    ? "Центр колеса"
                   : edited.Kind == ActionKind.Group
                        ? $"Группа: место {edited.Tag}"
                       : $"По кругу: место {edited.Tag}";
            RefreshPreview();
            RefreshPathState();
        }
        finally
        {
            _suspend = false;
        }
    }

    private void FlushEditorToModel()
    {
        if (Edited == null || LabelBox == null)
            return;

        Edited.Label = LabelBox.Text;
        Edited.Description = DescriptionBox.Text;
        string newValue = PathBox.Text.Trim();
        bool pathChanged = !string.Equals(Edited.Value, newValue, StringComparison.OrdinalIgnoreCase);
        Edited.Value = newValue;
        Edited.Arguments = ArgsBox.Text.Trim();
        if (RunAsAdminBox != null)
            Edited.RunAsAdmin = RunAsAdminBox.IsChecked == true;

        bool child = !ReferenceEquals(Edited, _selected);
        if (KindBox != null)
        {
            var kind = KindBox.SelectedIndex switch
            {
                0 => ActionKind.None,
                2 => ActionKind.Keys,
                3 => ActionKind.Group,
                _ => ActionKind.Launch
            };
            // Внутри группы: только запуск или клавиши (не ещё одна группа).
            if (child && kind is ActionKind.None or ActionKind.Group)
                kind = ActionKind.Launch;
            Edited.Kind = kind;
        }

        if (pathChanged && Edited.Kind == ActionKind.Launch)
        {
            Edited.IconPath = "";
            AppIconService.EnsureIcon(Edited);
            RefreshPreview();
        }
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_suspend || Edited == null)
            return;

        FlushEditorToModel();
        MarkDirty();
        RefreshPathState();
    }

    private void OnRunAsAdminClick(object sender, RoutedEventArgs e)
    {
        if (_suspend || Edited == null)
            return;
        Edited.RunAsAdmin = RunAsAdminBox.IsChecked == true;
        MarkDirty();
        RefreshPathState();
    }

    private void OnBackToGroup(object sender, RoutedEventArgs e)
    {
        if (_selected == null)
            return;
        _suspend = true;
        ChildList.SelectedIndex = -1;
        _suspend = false;
        PushToForm();
    }

    private void OnKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || Edited == null || LaunchFields == null)
            return;

        bool child = !ReferenceEquals(Edited, _selected);
        var kind = KindBox.SelectedIndex switch
        {
            0 => ActionKind.None,
            2 => ActionKind.Keys,
            3 => ActionKind.Group,
            _ => ActionKind.Launch
        };
        if (child && kind is ActionKind.None or ActionKind.Group)
            kind = ActionKind.Launch;

        Edited.Kind = kind;
        if (Edited.Kind == ActionKind.Group)
        {
            Edited.Value = "";
            Edited.Arguments = "";
            if (string.IsNullOrWhiteSpace(Edited.GroupLayout))
                Edited.GroupLayout = "apps";
            if (GroupLayoutBox != null)
                GroupLayoutBox.SelectedIndex = Edited.IsFoldersGroup ? 1: 0;
            if (string.IsNullOrWhiteSpace(Edited.Description)
                || Edited.Description.StartsWith("Открывает ", StringComparison.Ordinal)
                || Edited.Description.StartsWith("Запускает ", StringComparison.Ordinal))
            {
                Edited.Description = "Наведи или кликни: выедут добавленные пункты.";
                DescriptionBox.Text = Edited.Description;
            }
        }
        else if (Edited.Kind == ActionKind.Keys
                 && (string.IsNullOrWhiteSpace(Edited.Value) || Edited.Value.Contains('\\')))
        {
            Edited.Value = "Ctrl+W";
            PathBox.Text = Edited.Value;
        }

        ApplyKindUi(Edited.Kind);
        MarkDirty();
        RefreshPathState();
    }

    private void ApplyKindUi(ActionKind kind)
    {
        if (LaunchFields == null)
            return;
        bool showPath = kind is ActionKind.Launch or ActionKind.Keys;
        LaunchFields.Visibility = showPath ? Visibility.Visible : Visibility.Collapsed;
        bool launchExtras = kind == ActionKind.Launch;
        if (LaunchExtraFields != null)
            LaunchExtraFields.Visibility = launchExtras ? Visibility.Visible : Visibility.Collapsed;
        if (BrowseFolderBtn != null)
            BrowseFolderBtn.Visibility = launchExtras ? Visibility.Visible : Visibility.Collapsed;
        if (BrowseFileBtn != null)
            BrowseFileBtn.Visibility = launchExtras ? Visibility.Visible : Visibility.Collapsed;
        if (PathLabel != null)
            PathLabel.Text = kind == ActionKind.Keys ? "Сочетание" : "Путь";
        if (PathHint != null)
        {
            PathHint.Text = kind == ActionKind.Keys
                ? "Например Ctrl+W, Ctrl+Shift+T, Win+E, Alt+F4. Сработает в активном окне."
                : "Папка откроется в проводнике, программа запустится, адрес сайта уйдёт в браузер.";
        }
    }

    private void OnGroupLayoutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || _selected == null || GroupLayoutBox == null)
            return;
        if (_selected.Kind != ActionKind.Group)
            return;

        _selected.GroupLayout = GroupLayoutBox.SelectedIndex switch
        {
            1 => "folders",
            2 => "processes",
            _ => "apps"
        };
        _selected.IconPath = "";
        AppIconService.EnsureIcons(new[] { _selected });
        MarkDirty();
        if (ReferenceEquals(Edited, _selected))
        {
            RefreshPreview();
            RefreshPathState();
        }
    }

    private void RefreshPreview()
    {
        if (Edited == null)
            return;

        try
        {
            PreviewDisc.Background = Edited.HasFileIcon
                ? new SolidColorBrush(Color.FromRgb(0x28, 0x28, 0x2C))
               : (Brush)new BrushConverter().ConvertFromString(Edited.Tint)!;
        }
        catch
        {
            PreviewDisc.Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3E));
        }

        if (Edited.HasFileIcon)
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(Edited.IconPath, UriKind.Absolute);
                bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 40;
                bitmap.EndInit();
                bitmap.Freeze();
                PreviewDisc.Child = new System.Windows.Controls.Image
                {
                    Source = bitmap,
                    Width = 40,
                    Height = 40,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = System.Windows.VerticalAlignment.Center
                };
                return;
            }
            catch
            {
                // glyph fallback
            }
        }

        PreviewDisc.Child = new TextBlock
        {
            Text = Edited.Glyph,
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = 22,
            Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0xF4, 0xEE)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
    }

    private void RefreshPathState()
    {
        if (Edited == null)
            return;

        if (Edited.Kind == ActionKind.None)
        {
            PathState.Text = "Только закрывает колесо.";
            PathState.Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xF5, 0xF0, 0xE8));
            return;
        }

        if (Edited.Kind == ActionKind.Group && ReferenceEquals(Edited, _selected))
        {
            string mode = Edited.IsProcessGroup ? "процессы"
               : Edited.IsFoldersGroup ? "сетка папок": "список программ";
            PathState.Text = Edited.IsProcessGroup
                ? "Группа процессов: наведение показывает список, клик по иконке открывает диспетчер."
               : Edited.Children.Count == 0
                    ? $"Группа ({mode}): пункты ниже появятся при наведении."
                   : $"Группа ({mode}): при наведении выедет {Edited.Children.Count} пунктов.";
            PathState.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xC5, 0xA0));
            return;
        }

        if (string.IsNullOrWhiteSpace(Edited.Value))
        {
            PathState.Text = "Путь пустой. Укажи папку или файл.";
            PathState.Foreground = new SolidColorBrush(Color.FromRgb(0xD4, 0xA1, 0x9A));
            return;
        }

        if (Edited.PathMissing)
        {
            PathState.Text = Edited.RunAsAdmin
                ? "Путь не найден. Сними галочку админа или укажи актуальный файл."
               : "По этому пути сейчас ничего нет. Сохранить можно: заработает, когда файл появится.";
            PathState.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xC0, 0x78));
            return;
        }

        string baseState = MenuAction.IsWebAddress(Edited.Value) || MenuAction.IsProtocolTarget(Edited.Value)
            ? "Системная ссылка: откроется через Windows."
           : MenuAction.IsShellAppTarget(Edited.Value)
                ? "Приложение из Пуска (Store)."
               : Directory.Exists(Edited.Value)
                    ? "Папка на месте."
                   : File.Exists(Edited.Value)
                        ? "Файл на месте."
                       : "Имя программы: Windows поищет его в системе.";
        if (Edited.RunAsAdmin)
            baseState += " Запуск от администратора (UAC).";
        PathState.Text = baseState;
        PathState.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xC5, 0xA0));
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        if (_items.Count >= MenuStore.MaxItems)
        {
            Note("На колесе помещается центр и ещё 16 пунктов.");
            return;
        }

        if (ItemSearchBox.Text.Length > 0)
            ItemSearchBox.Text = "";

        var item = new MenuAction
        {
            Label = "Новый пункт",
            Description = "Открывает выбранную папку или программу.",
            Kind = ActionKind.Launch,
            Glyph = "\uE8B7",
            Tint = "#FF3E4E62"
        };
        _items.Add(item);
        MenuStore.Renumber(_items);
        ItemList.SelectedItem = item;
        MarkDirty();
        PathBox.Focus();
    }

    private void OnDuplicate(object sender, RoutedEventArgs e)
    {
        if (_selected == null)
            return;
        if (_items.Count >= MenuStore.MaxItems)
        {
            Note("На колесе помещается центр и ещё 16 пунктов.");
            return;
        }

        if (ItemSearchBox.Text.Length > 0)
            ItemSearchBox.Text = "";

        var copy = _selected.Clone();
        copy.Label = _selected.Label + ": копия";
        int index = _items.IndexOf(_selected);
        _items.Insert(index + 1, copy);
        MenuStore.Renumber(_items);
        ItemList.SelectedItem = copy;
        MarkDirty();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_selected == null)
            return;
        if (_items.Count <= 1)
        {
            Note("Последний пункт убрать нельзя: колесу нужен хотя бы центр.");
            return;
        }

        var answer = System.Windows.MessageBox.Show(this,
            $"Убрать «{_selected.Label}» с колеса?",
            "Zwmenu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        int index = _items.IndexOf(_selected);
        _items.RemoveAt(index);
        MenuStore.Renumber(_items);
        _itemView?.Refresh();
        MenuAction? pick = null;
        for (int i = Math.Min(index, _items.Count - 1); i >= 0; i--)
        {
            if (ItemMatches(_items[i]))
            {
                pick = _items[i];
                break;
            }
        }

        pick ??= _items.FirstOrDefault(ItemMatches);
        ItemList.SelectedItem = pick;
        MarkDirty();
    }

    private void OnMoveUp(object sender, RoutedEventArgs e) => Move(-1);

    private void OnMoveDown(object sender, RoutedEventArgs e) => Move(1);

    private void Move(int dir)
    {
        if (_selected == null)
            return;
        int index = _items.IndexOf(_selected);
        int next = index + dir;
        if (next < 0 || next >= _items.Count)
            return;

        _items.Move(index, next);
        MenuStore.Renumber(_items);
        ItemList.SelectedIndex = next;
        PushToForm();
        MarkDirty();
    }

    private void OnReset(object sender, RoutedEventArgs e)
    {
        var answer = System.Windows.MessageBox.Show(this,
            "Вернуть стандартные пункты? Текущий список в окне будет заменён. На диск это попадёт только после «Сохранить».",
            "Zwmenu",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        _items.Clear();
        foreach (var item in MenuAction.CreateDefaults())
            _items.Add(item);
        MenuStore.Renumber(_items);
        ItemList.SelectedIndex = 0;
        MarkDirty();
    }

    private void OnBrowseFolder(object sender, RoutedEventArgs e)
    {
        if (Edited == null)
            return;

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Папка, которую откроет этот пункт",
            Multiselect = false
        };
        if (Directory.Exists(Edited.Value))
            dialog.InitialDirectory = Edited.Value;

        if (dialog.ShowDialog(this) != true)
            return;

        ApplyPickedPath(dialog.FolderName, isFolder: true);
    }

    private void OnBrowseFile(object sender, RoutedEventArgs e)
    {
        if (Edited == null)
            return;

        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Программа, ярлык или файл",
            Filter = "Программы и ярлыки (*.exe;*.lnk)|*.exe;*.lnk|Все файлы (*.*)|*.*",
            CheckFileExists = true
        };
        if (File.Exists(Edited.Value))
            dialog.InitialDirectory = Path.GetDirectoryName(Edited.Value);

        if (dialog.ShowDialog(this) != true)
            return;

        ApplyPickedPath(dialog.FileName, isFolder: false);
    }

    private void ApplyPickedPath(string path, bool isFolder)
    {
        var target = Edited;
        if (target == null)
            return;

        string name = isFolder
            ? Path.GetFileName(path.TrimEnd('\\', '/'))
           : Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(name))
            name = path;

        bool placeholder = string.IsNullOrWhiteSpace(target.Label)
            || target.Label is "Новый пункт" or "Без названия";
        if (placeholder)
            target.Label = name;

        bool autoText = string.IsNullOrWhiteSpace(target.Description)
            || target.Description.StartsWith("Открывает ", StringComparison.Ordinal)
            || target.Description.StartsWith("Запускает ", StringComparison.Ordinal);
        if (autoText)
        {
            string ext = Path.GetExtension(path);
            bool program = ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase);
            target.Description = isFolder
                ? $"Открывает папку «{name}»."
               : program
                    ? $"Запускает «{name}»."
                   : $"Открывает «{name}».";
        }

        target.Value = path;
        target.Kind = ActionKind.Launch;
        target.IconPath = "";
        AppIconService.EnsureIcon(target);
        PushToForm();
        MarkDirty();
    }

    private void OnTest(object sender, RoutedEventArgs e)
    {
        if (Edited == null)
            return;
        if (Edited.Kind == ActionKind.None)
        {
            Note("Этот пункт только закрывает колесо: проверять нечего.");
            return;
        }

        var edited = Edited;
        Note("Проверяю запуск.");
        _ = Task.Run(() =>
        {
            string? error = null;
            void OnFailed(object? _, string message) => error = message;
            ActionDispatcher.ActionFailed += OnFailed;
            try
            {
                ActionDispatcher.Execute(edited);
            }
            finally
            {
                ActionDispatcher.ActionFailed -= OnFailed;
            }

            Dispatcher.BeginInvoke(() => Note(error ?? $"«{edited.Label}» открыто."));
        });
    }

    private void OnAddChild(object sender, RoutedEventArgs e)
    {
        if (_selected == null)
            return;
        if (_selected.Children.Count >= MenuStore.MaxChildren)
        {
            Note($"У одного пункта может выезжать не больше {MenuStore.MaxChildren}.");
            return;
        }

        var child = new MenuAction
        {
            Label = "Новый пункт",
            Description = "Открывает выбранную папку или программу.",
            Kind = ActionKind.Launch,
            Glyph = "\uE8B7",
            Tint = _selected.Tint
        };
        _selected.Children.Add(child);
        ChildList.SelectedItem = child;
        MarkDirty();
        PathBox.Focus();
    }

    private void OnRemoveChild(object sender, RoutedEventArgs e)
    {
        if (_selected == null || ChildList.SelectedItem is not MenuAction child)
            return;

        int index = _selected.Children.IndexOf(child);
        _selected.Children.Remove(child);
        if (_selected.Children.Count > 0)
            ChildList.SelectedIndex = Math.Min(index, _selected.Children.Count - 1);
        MarkDirty();
    }

    private void OnChildUp(object sender, RoutedEventArgs e) => MoveChild(-1);

    private void OnChildDown(object sender, RoutedEventArgs e) => MoveChild(1);

    private void MoveChild(int dir)
    {
        if (_selected == null || ChildList.SelectedItem is not MenuAction child)
            return;
        int index = _selected.Children.IndexOf(child);
        int next = index + dir;
        if (next < 0 || next >= _selected.Children.Count)
            return;

        _selected.Children.Move(index, next);
        ChildList.SelectedIndex = next;
        MarkDirty();
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        try
        {
            MenuStore.RevealFile();
        }
        catch (Exception ex)
        {
            Note("Не удалось открыть папку: " + ex.Message);
        }
    }

    private void OnAutostartClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        bool want = AutostartBox.IsChecked == true;
        if (!AutostartService.SetEnabled(want))
        {
            _suspend = true;
            AutostartBox.IsChecked = AutostartService.IsEnabled();
            _suspend = false;
            Note("Не удалось изменить автозапуск. Проверьте права Windows.");
            return;
        }

        Note(want
            ? "Автозапуск включён: Zwmenu стартует вместе с Windows."
            : "Автозапуск выключен.");
    }

    private void FillMiddleClickModeCombo()
    {
        var items = new List<MiddleClickModeItem>
        {
            new("hold", "Удержание открывает колесо, короткий клик как в Windows"),
            new("instant", "Сразу открывать колесо"),
            new("alt", "Колесо только вместе с Alt")
        };
        MiddleClickModeCombo.ItemsSource = items;
        string cur = AppearanceStore.GetMiddleClickMode() switch
        {
            MiddleButtonMode.Instant => "instant",
            MiddleButtonMode.Alt => "alt",
            _ => "hold"
        };
        int idx = items.FindIndex(i => i.Id == cur);
        MiddleClickModeCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void OnMiddleClickModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend) return;
        if (MiddleClickModeCombo.SelectedItem is not MiddleClickModeItem pick)
            return;

        var s = AppearanceStore.Current;
        s.MiddleClickMode = pick.Id;
        AppearanceStore.Save(s);
        Note(pick.Id switch
        {
            "instant" => "Средняя кнопка сразу открывает колесо.",
            "alt" => "Колесо открывается средней кнопкой вместе с Alt.",
            _ => "Короткий клик средней кнопкой остаётся как в Windows."
        });
    }

    private void FillDictation()
    {
        var s = ScreenshotStore.Current;
        var sideItems = new List<MiddleClickModeItem>
        {
            new("1", "Боковая назад"),
            new("2", "Боковая вперёд"),
            new("0", "Не использовать мышь")
        };
        DictationSideCombo.ItemsSource = sideItems;
        string cur = s.DictationSideButton switch
        {
            2 => "2",
            0 => "0",
            _ => "1"
        };
        int idx = sideItems.FindIndex(i => i.Id == cur);
        DictationSideCombo.SelectedIndex = idx >= 0 ? idx : 0;

        FillDictationHotkeyCombo();
        FillDictationMicCombo();

        DictationHudBox.IsChecked = s.DictationShowHud;
        DictationSoundsBox.IsChecked = s.DictationSounds;
        DictationPasteBox.IsChecked = s.DictationAutoPaste;
        DictationCapBox.IsChecked = s.DictationCapitalize;
        DictationSpaceBox.IsChecked = s.DictationTrailingSpace;
        if (DictationVoiceCmdBox != null)
            DictationVoiceCmdBox.IsChecked = s.DictationVoiceCommands;

        if (DictationLangCombo != null)
        {
            var langs = new List<MiddleClickModeItem>
            {
                new("0", "Русский и украинский"),
                new("1", "Только русский"),
                new("2", "Только украинский")
            };
            DictationLangCombo.ItemsSource = langs;
            string langId = s.DictationLangMode switch
            {
                1 => "1",
                2 => "2",
                _ => "0"
            };
            int li = langs.FindIndex(i => i.Id == langId);
            DictationLangCombo.SelectedIndex = li >= 0 ? li : 0;
        }

        DictationQuietSlider.Value = s.DictationQuietMs;
        DictationBufferSlider.Value = s.DictationBufferMs;
        DictationHudMsSlider.Value = s.DictationHudMs;
        DictationPasteDelaySlider.Value = s.DictationPasteDelayMs;
        UpdateDictationTimingLabels();
    }

    private void FillDictationHotkeyCombo()
    {
        var s = ScreenshotStore.Current;
        var keys = new List<HotkeyItem> { new(0, "Нет") };
        for (int vk = 0x70; vk <= 0x7B; vk++)
            keys.Add(new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
        keys.Add(new HotkeyItem(0x2D, "Insert"));
        keys.Add(new HotkeyItem(0x91, "Scroll Lock"));
        if (s.DictationHotkey != 0 && keys.All(k => k.Vk != s.DictationHotkey))
            keys.Insert(1, new HotkeyItem(s.DictationHotkey, ScreenshotStore.HotkeyTitle(s.DictationHotkey)));
        DictationHotkeyCombo.ItemsSource = keys;
        int idx = keys.FindIndex(k => k.Vk == s.DictationHotkey);
        DictationHotkeyCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void FillDictationMicCombo()
    {
        var s = ScreenshotStore.Current;
        var items = new List<MicItem> { new(-1, "По умолчанию") };
        try
        {
            int n = NAudio.Wave.WaveIn.DeviceCount;
            for (int i = 0; i < n; i++)
            {
                string name;
                try { name = NAudio.Wave.WaveIn.GetCapabilities(i).ProductName; }
                catch { name = "Микрофон " + i; }
                if (string.IsNullOrWhiteSpace(name))
                    name = "Микрофон " + i;
                items.Add(new MicItem(i, FullMicName(name.Trim())));
            }
        }
        catch
        {
            // без NAudio списка — только «по умолчанию»
        }

        DictationMicCombo.ItemsSource = items;
        int want = s.DictationMicDevice;
        int idx = items.FindIndex(m => m.Index == want);
        if (idx < 0)
            idx = 0;
        DictationMicCombo.SelectedIndex = idx;
    }

    private void OnDictationSideChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend) return;
        if (DictationSideCombo.SelectedItem is not MiddleClickModeItem pick)
            return;
        if (!int.TryParse(pick.Id, out int side))
            return;

        var s = ScreenshotStore.Current;
        if (s.DictationSideButton == side)
            return;
        s.DictationSideButton = side;
        ScreenshotStore.Save(s);
        Saved?.Invoke(this, EventArgs.Empty);
        Note(DictationTriggerNote(s));
    }

    private void OnDictationHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend) return;
        if (DictationHotkeyCombo.SelectedItem is not HotkeyItem item)
            return;

        var s = ScreenshotStore.Current;
        if (s.DictationHotkey == item.Vk)
            return;
        if (item.Vk != 0 && ConflictsWithOtherHotkey(item.Vk, s, ignoreDictation: true))
        {
            Note(HotkeyConflictMessage(item.Vk, s));
            ReselectHotkey(DictationHotkeyCombo, s.DictationHotkey);
            return;
        }

        s.DictationHotkey = item.Vk;
        ScreenshotStore.Save(s);
        Saved?.Invoke(this, EventArgs.Empty);
        Note(DictationTriggerNote(s));
    }

    private void OnDictationHotkeyAssign(object sender, RoutedEventArgs e)
    {
        if (_assignWhich != null)
        {
            StopHotkeyAssign();
            return;
        }

        _assignWhich = "dictation";
        ScreenshotStore.SuspendHotkey = true;
        ScreenshotStore.SuspendDictationCapture = true;
        DictationHotkeyAssign.Content = "Жду…";
        Note("Нажмите боковую кнопку мыши или клавишу. Esc отменяет.");
    }

    private void SelectDictationSide(byte side)
    {
        if (side is not (1 or 2))
            return;
        var s = ScreenshotStore.Current;
        s.DictationSideButton = side;
        // Клавишу не трогаем: мышь и клавиатура могут жить вместе.
        ScreenshotStore.Save(s);
        Saved?.Invoke(this, EventArgs.Empty);

        _suspend = true;
        if (DictationSideCombo.ItemsSource is List<MiddleClickModeItem> items)
        {
            int idx = items.FindIndex(i => i.Id == side.ToString());
            if (idx >= 0)
                DictationSideCombo.SelectedIndex = idx;
        }
        _suspend = false;
        Note(DictationTriggerNote(s));
    }

    private void SelectDictationHotkey(int vk)
    {
        if (DictationHotkeyCombo.ItemsSource is not List<HotkeyItem> keys)
            return;

        var s = ScreenshotStore.Current;
        if (ConflictsWithOtherHotkey(vk, s, ignoreDictation: true))
        {
            Note(HotkeyConflictMessage(vk, s));
            return;
        }

        if (keys.All(k => k.Vk != vk))
        {
            keys.Insert(1, new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
            DictationHotkeyCombo.ItemsSource = null;
            DictationHotkeyCombo.ItemsSource = keys;
        }

        _suspend = true;
        DictationHotkeyCombo.SelectedIndex = keys.FindIndex(k => k.Vk == vk);
        _suspend = false;
        s.DictationHotkey = vk;
        ScreenshotStore.Save(s);
        Saved?.Invoke(this, EventArgs.Empty);
        Note(DictationTriggerNote(s));
    }

    private void OnDictationMicRefresh(object sender, RoutedEventArgs e)
    {
        _suspend = true;
        FillDictationMicCombo();
        _suspend = false;
        Note("Список микрофонов обновлён.");
    }

    private void OnDictationMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend) return;
        if (DictationMicCombo.SelectedItem is not MicItem item)
            return;
        var s = ScreenshotStore.Current;
        if (s.DictationMicDevice == item.Index)
            return;
        s.DictationMicDevice = item.Index;
        ScreenshotStore.Save(s);
        Note(item.Index < 0
            ? "Микрофон: устройство по умолчанию."
            : "Микрофон: " + item.Title + ".");
    }

    private void OnDictationHudClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationShowHud = DictationHudBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationShowHud ? "Текст по центру экрана включён." : "Текст по центру экрана выключен.");
    }

    private void OnDictationSoundsClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationSounds = DictationSoundsBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationSounds
            ? "Звуки диктовки включены."
            : "Звуки диктовки выключены.");
        if (s.DictationSounds)
            DictationCue.PlayStart();
    }

    private void OnDictationPasteClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationAutoPaste = DictationPasteBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationAutoPaste
            ? "После диктовки сразу вставка в окно."
            : "После диктовки текст остаётся в буфере.");
    }

    private void OnDictationCapClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationCapitalize = DictationCapBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationCapitalize ? "Первая буква будет заглавной." : "Регистр остаётся как в распознавании.");
    }

    private void OnDictationSpaceClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationTrailingSpace = DictationSpaceBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationTrailingSpace
            ? "После фразы добавляется пробел."
            : "Пробел после фразы не добавляется.");
    }

    private void OnDictationVoiceCmdClick(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationVoiceCommands = DictationVoiceCmdBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.DictationVoiceCommands
            ? "Голосовые команды включены."
            : "Распознанная речь вставляется только текстом.");
    }

    private void OnDictationLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || DictationLangCombo?.SelectedItem is not MiddleClickModeItem item)
            return;
        var s = ScreenshotStore.Current;
        s.DictationLangMode = item.Id switch
        {
            "1" => 1,
            "2" => 2,
            _ => 0
        };
        ScreenshotStore.Save(s);
        if (s.DictationLangMode is 0 or 2)
            _ = VoskModelStore.PreloadUkAsync();
        Note(s.DictationLangMode switch
        {
            1 => "Распознаётся только русский.",
            2 => "Распознаётся только украинский.",
            _ => "Распознаются русский и украинский."
        });
    }

    private void OnDictationQuietChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend) return;
        UpdateDictationTimingLabels();
    }

    private void OnDictationBufferChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend) return;
        UpdateDictationTimingLabels();
    }

    private void OnDictationHudMsChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend) return;
        UpdateDictationTimingLabels();
    }

    private void OnDictationPasteDelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend) return;
        UpdateDictationTimingLabels();
    }

    private void OnDictationTimingCommit(object sender, RoutedEventArgs e)
    {
        if (_suspend) return;
        var s = ScreenshotStore.Current;
        s.DictationQuietMs = (int)DictationQuietSlider.Value;
        s.DictationBufferMs = (int)DictationBufferSlider.Value;
        s.DictationHudMs = (int)DictationHudMsSlider.Value;
        s.DictationPasteDelayMs = (int)DictationPasteDelaySlider.Value;
        ScreenshotStore.Save(s);
        UpdateDictationTimingLabels();
        Note("Параметры диктовки сохранены.");
    }

    private void UpdateDictationTimingLabels()
    {
        // Пока грузится XAML, слайдеры уже шлют ValueChanged — подписи ещё могут быть null.
        if (DictationQuietLabel == null
            || DictationBufferLabel == null
            || DictationHudMsLabel == null
            || DictationPasteDelayLabel == null
            || DictationQuietSlider == null
            || DictationBufferSlider == null
            || DictationHudMsSlider == null
            || DictationPasteDelaySlider == null)
            return;

        DictationQuietLabel.Text = ((int)DictationQuietSlider.Value) + " мс";
        DictationBufferLabel.Text = ((int)DictationBufferSlider.Value) + " мс";
        DictationHudMsLabel.Text = ((int)DictationHudMsSlider.Value) + " мс";
        DictationPasteDelayLabel.Text = ((int)DictationPasteDelaySlider.Value) + " мс";
    }

    private static string DictationTriggerNote(ScreenshotSettings s)
    {
        bool mouse = s.DictationSideButton is 1 or 2;
        bool key = s.DictationHotkey != 0;
        if (!mouse && !key)
            return "Диктовка выключена: назначь кнопку мыши или клавишу.";
        string m = s.DictationSideButton switch
        {
            1 => "X1",
            2 => "X2",
            _ => ""
        };
        string k = key ? ScreenshotStore.HotkeyTitle(s.DictationHotkey) : "";
        if (mouse && key)
            return $"Диктовка: удерживай {m} или {k}.";
        if (mouse)
            return $"Диктовка: удерживай {m}.";
        return $"Диктовка: удерживай {k}.";
    }

    private static bool ConflictsWithOtherHotkey(int vk, ScreenshotSettings s, bool ignoreDictation)
    {
        if (vk == s.Hotkey || vk == s.ClipHotkey || vk == s.TranslateHotkey)
            return true;
        if (!ignoreDictation && vk == s.DictationHotkey && s.DictationHotkey != 0)
            return true;
        return false;
    }

    private static string HotkeyConflictMessage(int vk, ScreenshotSettings s)
    {
        if (vk == s.Hotkey) return "Эта клавиша уже у снимка.";
        if (vk == s.ClipHotkey) return "Эта клавиша уже у клипа.";
        if (vk == s.TranslateHotkey) return "Эта клавиша уже у перевода.";
        if (vk == s.DictationHotkey) return "Эта клавиша уже у диктовки.";
        return "Клавиша занята.";
    }

    // WaveIn отдаёт имя не длиннее 31 знака. Полное имя берём из WASAPI, если совпадение одно.
    private static string FullMicName(string shortName)
    {
        if (string.IsNullOrWhiteSpace(shortName))
            return shortName;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            string? hit = null;
            int hits = 0;
            foreach (MMDevice device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (device)
                {
                    string full = (device.FriendlyName ?? "").Trim();
                    if (full.Length == 0)
                        continue;
                    if (!full.StartsWith(shortName, StringComparison.CurrentCultureIgnoreCase))
                        continue;
                    hit = full;
                    hits++;
                }
            }

            if (hits == 1 && !string.IsNullOrEmpty(hit))
                return hit;
        }
        catch
        {
            // без полного имени остаётся короткая подпись WaveIn
        }

        return shortName;
    }

    private sealed class MicItem
    {
        public MicItem(int index, string title)
        {
            Index = index;
            Title = title;
        }

        public int Index { get; }
        public string Title { get; }
        public override string ToString() => Title;
    }

    private sealed class MiddleClickModeItem
    {
        public MiddleClickModeItem(string id, string title)
        {
            Id = id;
            Title = title;
        }

        public string Id { get; }
        public string Title { get; }
        public override string ToString() => Title;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e) => TrySave();

    private bool TrySave()
    {
        // Сбросить поля формы в модель до записи: иначе последний ввод мог ещё не уйти в объект.
        FlushEditorToModel();

        foreach (var item in _items)
        {
            item.Label = item.Label.Trim();
            if (item.Label.Length == 0)
                item.Label = "Без названия";
            item.Description = item.Description.Trim();
            item.Value = item.Value.Trim();
            item.Arguments = item.Arguments.Trim();
            foreach (var child in item.Children)
            {
                child.Label = child.Label.Trim();
                if (child.Label.Length == 0)
                    child.Label = "Без названия";
                child.Description = child.Description.Trim();
                child.Value = child.Value.Trim();
                child.Arguments = child.Arguments.Trim();
            }
        }
        MenuStore.Renumber(_items);

        try
        {
            MenuStore.Save(_items);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this,
                "Не удалось записать настройки: " + ex.Message,
                "Zwmenu",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        _dirty = false;
        FooterStatus.Text = "Сохранено. Следующее колесо уже с этими пунктами.";
        FooterStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xA8, 0xC5, 0xA0));
        Saved?.Invoke(this, EventArgs.Empty);
        if (_selected != null)
            PushToForm();
        return true;
    }

    private void MarkDirty()
    {
        _dirty = true;
        FooterStatus.Text = "Есть несохранённые изменения.";
        FooterStatus.Foreground = new SolidColorBrush(Color.FromRgb(0xE0, 0xC0, 0x78));
        SyncFooter();
    }

    private void FillScreenshot()
    {
        var s = ScreenshotStore.Current;
        var keys = new List<HotkeyItem>();
        for (int vk = 0x70; vk <= 0x7B; vk++)
            keys.Add(new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
        keys.Add(new HotkeyItem(0x2C, "Print Screen"));
        if (keys.All(k => k.Vk != s.Hotkey))
            keys.Insert(0, new HotkeyItem(s.Hotkey, ScreenshotStore.HotkeyTitle(s.Hotkey)));

        ShotHotkeyCombo.ItemsSource = keys;
        int idx = keys.FindIndex(k => k.Vk == s.Hotkey);
        ShotHotkeyCombo.SelectedIndex = idx >= 0 ? idx : 0;

        var clipKeys = new List<HotkeyItem>();
        for (int vk = 0x70; vk <= 0x7B; vk++)
            clipKeys.Add(new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
        if (clipKeys.All(k => k.Vk != s.ClipHotkey))
            clipKeys.Insert(0, new HotkeyItem(s.ClipHotkey, ScreenshotStore.HotkeyTitle(s.ClipHotkey)));
        ClipHotkeyCombo.ItemsSource = clipKeys;
        int clipIdx = clipKeys.FindIndex(k => k.Vk == s.ClipHotkey);
        ClipHotkeyCombo.SelectedIndex = clipIdx >= 0 ? clipIdx : 0;

        ClipSecondsCombo.ItemsSource = new List<SecondsItem>
        {
            new(5),
            new(10),
            new(15)
        };
        ClipSecondsCombo.SelectedIndex = s.ClipSeconds switch
        {
            5 => 0,
            15 => 2,
            _ => 1
        };

        ShotNotifyBox.IsChecked = s.ShowNotifications;
        ShotRememberBox.IsChecked = s.RememberRegion;
        ShotCursorBox.IsChecked = s.CaptureCursor;

        ShotFormatCombo.ItemsSource = new List<FormatItem>
        {
            new("png", "PNG"),
            new("jpeg", "JPEG")
        };
        ShotFormatCombo.SelectedIndex = string.Equals(s.Format, "jpeg", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        ShotQualitySlider.Value = s.Quality;
        UpdateQualityUi();
    }

    private void OnShotHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (ShotHotkeyCombo.SelectedItem is not HotkeyItem item)
            return;

        var s = ScreenshotStore.Current;
        if (s.Hotkey == item.Vk)
            return;
        if (item.Vk == s.ClipHotkey)
        {
            Note("Эта клавиша уже у клипа.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        if (item.Vk == s.TranslateHotkey)
        {
            Note("Эта клавиша уже у перевода.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        if (item.Vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        s.Hotkey = item.Vk;
        ScreenshotStore.Save(s);
        Note($"Скриншот: {item.Title}.");
    }

    private void OnClipHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (ClipHotkeyCombo.SelectedItem is not HotkeyItem item)
            return;

        var s = ScreenshotStore.Current;
        if (s.ClipHotkey == item.Vk)
            return;
        if (item.Vk == s.Hotkey)
        {
            Note("Эта клавиша уже у снимка.");
            ReselectHotkey(ClipHotkeyCombo, s.ClipHotkey);
            return;
        }

        if (item.Vk == s.TranslateHotkey)
        {
            Note("Эта клавиша уже у перевода.");
            ReselectHotkey(ClipHotkeyCombo, s.ClipHotkey);
            return;
        }

        if (item.Vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            ReselectHotkey(ClipHotkeyCombo, s.ClipHotkey);
            return;
        }

        s.ClipHotkey = item.Vk;
        ScreenshotStore.Save(s);
        Note($"Клип: {item.Title}.");
    }

    private void OnClipSecondsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (ClipSecondsCombo.SelectedItem is not SecondsItem item)
            return;
        var s = ScreenshotStore.Current;
        if (s.ClipSeconds == item.Seconds)
            return;
        s.ClipSeconds = item.Seconds;
        ScreenshotStore.Save(s);
        Note($"Запись длится до {item.Seconds} с.");
    }

    private void OnClipHotkeyAssign(object sender, RoutedEventArgs e)
    {
        if (_assignWhich != null)
        {
            StopHotkeyAssign();
            return;
        }

        _assignWhich = "clip";
        ScreenshotStore.SuspendHotkey = true;
        ClipHotkeyAssign.Content = "Жду клавишу…";
        Note("Нажмите клавишу для записи. Esc оставляет прежнюю.");
    }

    private void OnShotHotkeyAssign(object sender, RoutedEventArgs e)
    {
        if (_assignWhich != null)
        {
            StopHotkeyAssign();
            return;
        }

        _assignWhich = "shot";
        ScreenshotStore.SuspendHotkey = true;
        ShotHotkeyAssign.Content = "Жду клавишу…";
        Note("Нажмите клавишу для снимка. Esc оставляет прежнюю.");
    }

    private void StopHotkeyAssign()
    {
        _assignWhich = null;
        ScreenshotStore.SuspendHotkey = false;
        ScreenshotStore.SuspendDictationCapture = false;
        ShotHotkeyAssign.Content = "Назначить";
        ClipHotkeyAssign.Content = "Назначить";
        TranslateHotkeyAssign.Content = "Назначить";
        DictationHotkeyAssign.Content = "Назначить";
    }

    private void SelectHotkey(int vk)
    {
        if (ShotHotkeyCombo.ItemsSource is not List<HotkeyItem> keys)
            return;

        if (keys.All(k => k.Vk != vk))
        {
            keys.Insert(0, new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
            ShotHotkeyCombo.ItemsSource = null;
            ShotHotkeyCombo.ItemsSource = keys;
        }

        _suspend = true;
        ShotHotkeyCombo.SelectedIndex = keys.FindIndex(k => k.Vk == vk);
        _suspend = false;

        var s = ScreenshotStore.Current;
        if (vk == s.ClipHotkey)
        {
            Note("Эта клавиша уже у клипа.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        if (vk == s.TranslateHotkey)
        {
            Note("Эта клавиша уже у перевода.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        if (vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            ReselectHotkey(ShotHotkeyCombo, s.Hotkey);
            return;
        }

        s.Hotkey = vk;
        ScreenshotStore.Save(s);
        Note($"Скриншот: {ScreenshotStore.HotkeyTitle(vk)}.");
    }

    private void SelectClipHotkey(int vk)
    {
        if (ClipHotkeyCombo.ItemsSource is not List<HotkeyItem> keys)
            return;

        var s = ScreenshotStore.Current;
        if (vk == s.Hotkey)
        {
            Note("Эта клавиша уже у снимка.");
            return;
        }

        if (vk == s.TranslateHotkey)
        {
            Note("Эта клавиша уже у перевода.");
            return;
        }

        if (vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            return;
        }

        if (keys.All(k => k.Vk != vk))
        {
            keys.Insert(0, new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
            ClipHotkeyCombo.ItemsSource = null;
            ClipHotkeyCombo.ItemsSource = keys;
        }

        _suspend = true;
        ClipHotkeyCombo.SelectedIndex = keys.FindIndex(k => k.Vk == vk);
        _suspend = false;
        s.ClipHotkey = vk;
        ScreenshotStore.Save(s);
        Note($"Клип: {ScreenshotStore.HotkeyTitle(vk)}.");
    }

    private void FillTranslateHotkey()
    {
        var s = ScreenshotStore.Current;
        var keys = new List<HotkeyItem>();
        for (int vk = 0x70; vk <= 0x7B; vk++)
            keys.Add(new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
        if (keys.All(k => k.Vk != s.TranslateHotkey))
            keys.Insert(0, new HotkeyItem(s.TranslateHotkey, ScreenshotStore.HotkeyTitle(s.TranslateHotkey)));
        TranslateHotkeyCombo.ItemsSource = keys;
        int idx = keys.FindIndex(k => k.Vk == s.TranslateHotkey);
        TranslateHotkeyCombo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private void OnTranslateHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (TranslateHotkeyCombo.SelectedItem is not HotkeyItem item)
            return;

        var s = ScreenshotStore.Current;
        if (s.TranslateHotkey == item.Vk)
            return;
        if (item.Vk == s.Hotkey)
        {
            Note("Эта клавиша уже у снимка.");
            ReselectHotkey(TranslateHotkeyCombo, s.TranslateHotkey);
            return;
        }

        if (item.Vk == s.ClipHotkey)
        {
            Note("Эта клавиша уже у клипа.");
            ReselectHotkey(TranslateHotkeyCombo, s.TranslateHotkey);
            return;
        }

        if (item.Vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            ReselectHotkey(TranslateHotkeyCombo, s.TranslateHotkey);
            return;
        }

        s.TranslateHotkey = item.Vk;
        ScreenshotStore.Save(s);
        Note($"Перевод буфера: {item.Title}.");
    }

    private void OnTranslateHotkeyAssign(object sender, RoutedEventArgs e)
    {
        if (_assignWhich != null)
        {
            StopHotkeyAssign();
            return;
        }

        _assignWhich = "translate";
        ScreenshotStore.SuspendHotkey = true;
        TranslateHotkeyAssign.Content = "Жду клавишу…";
        Note("Нажмите клавишу для перевода. Esc оставляет прежнюю.");
    }

    private void SelectTranslateHotkey(int vk)
    {
        if (TranslateHotkeyCombo.ItemsSource is not List<HotkeyItem> keys)
            return;

        var s = ScreenshotStore.Current;
        if (vk == s.Hotkey)
        {
            Note("Эта клавиша уже у снимка.");
            return;
        }

        if (vk == s.ClipHotkey)
        {
            Note("Эта клавиша уже у клипа.");
            return;
        }

        if (vk == s.DictationHotkey && s.DictationHotkey != 0)
        {
            Note("Эта клавиша уже у диктовки.");
            return;
        }

        if (keys.All(k => k.Vk != vk))
        {
            keys.Insert(0, new HotkeyItem(vk, ScreenshotStore.HotkeyTitle(vk)));
            TranslateHotkeyCombo.ItemsSource = null;
            TranslateHotkeyCombo.ItemsSource = keys;
        }

        _suspend = true;
        TranslateHotkeyCombo.SelectedIndex = keys.FindIndex(k => k.Vk == vk);
        _suspend = false;
        s.TranslateHotkey = vk;
        ScreenshotStore.Save(s);
        Note($"Перевод буфера: {ScreenshotStore.HotkeyTitle(vk)}.");
    }

    private void ReselectHotkey(System.Windows.Controls.ComboBox combo, int vk)
    {
        if (combo.ItemsSource is not List<HotkeyItem> keys)
            return;
        int idx = keys.FindIndex(k => k.Vk == vk);
        if (idx < 0)
            return;
        _suspend = true;
        combo.SelectedIndex = idx;
        _suspend = false;
    }

    private void OnShotNotifyClick(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var s = ScreenshotStore.Current;
        s.ShowNotifications = ShotNotifyBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.ShowNotifications
            ? "Уведомления скриншота включены."
            : "Уведомления скриншота выключены.");
    }

    private void OnShotRememberClick(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var s = ScreenshotStore.Current;
        s.RememberRegion = ShotRememberBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.RememberRegion
            ? "Следующий снимок откроет прошлую область."
            : "Следующий снимок снова на весь экран.");
    }

    private void OnShotCursorClick(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        var s = ScreenshotStore.Current;
        s.CaptureCursor = ShotCursorBox.IsChecked == true;
        ScreenshotStore.Save(s);
        Note(s.CaptureCursor
            ? "Курсор попадёт на скриншот."
            : "Курсор на скриншоте не сохраняется.");
    }

    private void OnShotFormatChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (ShotFormatCombo.SelectedItem is not FormatItem item)
            return;

        var s = ScreenshotStore.Current;
        s.Format = item.Id;
        ScreenshotStore.Save(s);
        UpdateQualityUi();
        Note(item.Id == "jpeg" ? "Формат скриншота: JPEG." : "Формат скриншота: PNG.");
    }

    private void OnShotQualityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suspend || ShotQualityLabel == null)
            return;
        UpdateQualityUi();
        if (ShotQualitySlider.IsMouseCaptureWithin)
            return;
        SaveQuality();
    }

    private void OnShotQualityCommit(object sender, RoutedEventArgs e)
    {
        if (_suspend)
            return;
        SaveQuality();
    }

    private void SaveQuality()
    {
        var s = ScreenshotStore.Current;
        int q = (int)Math.Round(ShotQualitySlider.Value);
        if (s.Quality == q)
            return;
        s.Quality = q;
        ScreenshotStore.Save(s);
    }

    private void UpdateQualityUi()
    {
        int q = (int)Math.Round(ShotQualitySlider.Value);
        ShotQualityLabel.Text = q.ToString();
        bool jpeg = ShotFormatCombo.SelectedItem is FormatItem item && item.Id == "jpeg";
        ShotQualitySlider.IsEnabled = jpeg;
        ShotQualityHint.Opacity = jpeg ? 0.85 : 0.58;
        ShotQualityHint.Visibility = jpeg ? Visibility.Visible : Visibility.Collapsed;
        ShotQualityHint.Text = jpeg
            ? "Чем выше качество JPEG, тем чётче и тяжелее файл."
            : "";
    }

    private sealed class HotkeyItem
    {
        public HotkeyItem(int vk, string title)
        {
            Vk = vk;
            Title = title;
        }

        public int Vk { get; }
        public string Title { get; }
        public override string ToString() => Title;
    }

    private sealed class SecondsItem
    {
        public SecondsItem(int seconds) => Seconds = seconds;
        public int Seconds { get; }
        public string Title => Seconds + " секунд";
        public override string ToString() => Title;
    }

    private sealed class FormatItem
    {
        public FormatItem(string id, string title)
        {
            Id = id;
            Title = title;
        }

        public string Id { get; }
        public string Title { get; }
        public override string ToString() => Title;
    }

    private void Note(string text)
    {
        FooterStatus.Text = text;
        FooterStatus.Foreground = new SolidColorBrush(Color.FromArgb(0xD0, 0xF5, 0xF0, 0xE8));
        SyncFooter();
    }

    private void SyncFooter()
    {
        bool wheel = _page == "wheel";
        bool note = !string.IsNullOrWhiteSpace(FooterStatus.Text);
        FooterBar.Visibility = wheel || note ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSettingsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src)
            return;
        Slider? slider = FindParent<Slider>(src);
        if (slider == null)
            return;
        e.Handled = true;
        ScrollViewer? scroll = FindParent<ScrollViewer>(slider);
        if (scroll == null)
            return;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta);
    }

    private void FitDensePages()
    {
        double wide = ActualWidth;
        if (ShelfLayoutGrid != null)
            ShelfLayoutGrid.Columns = wide >= 1180 ? 6 : wide >= 980 ? 4 : 3;
        if (RingLookGrid != null)
            RingLookGrid.Columns = wide >= 1100 ? 2 : 1;

        bool compact = wide < 1120;
        FitWheelSplit(compact);
        FitCardRow(RunCards, new FrameworkElement[] { RunSystemCard, RunMiddleCard, RunTranslateCard }, compact, new[] { 1d, 1.4d, 1d });
        FitCardRow(DictationCards, new FrameworkElement[] { DictationEnableCard, DictationAfterCard, DictationAccuracyCard }, compact, new[] { 1d, 1d, 1d });
    }

    private void FitWheelSplit(bool compact)
    {
        if (WheelSplit == null || WheelListPane == null || Editor == null)
            return;

        WheelSplit.ColumnDefinitions.Clear();
        WheelSplit.RowDefinitions.Clear();
        Editor.ColumnDefinitions.Clear();
        Editor.RowDefinitions.Clear();
        FrameworkElement editorMain = (FrameworkElement)Editor.Children[0];
        if (compact)
        {
            WheelSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            WheelSplit.RowDefinitions.Add(new RowDefinition { Height = new GridLength(300) });
            WheelSplit.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            WheelSplit.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(WheelListPane, 0);
            Grid.SetRow(WheelListPane, 0);
            Grid.SetColumn(Editor, 0);
            Grid.SetRow(Editor, 2);

            Editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Editor.RowDefinitions.Add(new RowDefinition { Height = new GridLength(8) });
            Editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(editorMain, 0);
            Grid.SetRow(editorMain, 0);
            Grid.SetColumn(WheelSidePane, 0);
            Grid.SetRow(WheelSidePane, 2);
        }
        else
        {
            WheelSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(278), MinWidth = 240 });
            WheelSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            WheelSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
            Grid.SetColumn(WheelListPane, 0);
            Grid.SetRow(WheelListPane, 0);
            Grid.SetColumn(Editor, 2);
            Grid.SetRow(Editor, 0);

            Editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            Editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            Editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(292), MinWidth = 240 });
            Grid.SetColumn(editorMain, 0);
            Grid.SetRow(editorMain, 0);
            Grid.SetColumn(WheelSidePane, 2);
            Grid.SetRow(WheelSidePane, 0);
        }
    }

    private static void FitCardRow(Grid? grid, FrameworkElement[] cards, bool stack, double[] stars)
    {
        if (grid == null)
            return;

        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        if (stack)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null)
                    continue;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(cards[i], 0);
                Grid.SetRow(cards[i], i);
                cards[i].Margin = new Thickness(0, 0, 0, i == cards.Length - 1 ? 0 : 8);
            }
            return;
        }

        for (int i = 0; i < cards.Length; i++)
        {
            double star = i < stars.Length ? stars[i] : 1;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(star, GridUnitType.Star) });
            if (i < cards.Length - 1)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            if (cards[i] == null)
                continue;
            Grid.SetRow(cards[i], 0);
            Grid.SetColumn(cards[i], i * 2);
            cards[i].Margin = new Thickness(0);
        }
    }

    private void HookComboWrap(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.ComboBox box)
            {
                box.DropDownOpened -= OnComboDropOpened;
                box.DropDownOpened += OnComboDropOpened;
                box.SizeChanged -= OnComboSized;
                box.SizeChanged += OnComboSized;
            }

            HookComboWrap(child);
        }
    }

    private void OnComboSized(object sender, SizeChangedEventArgs e)
    {
        if (sender is System.Windows.Controls.ComboBox box)
            FitComboLines(box);
    }

    private void OnComboLineLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBlock block)
            return;
        FitComboLine(block);
        block.Dispatcher.BeginInvoke(() => FitComboLine(block), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnComboLineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is TextBlock block)
            FitComboLine(block);
    }

    private void OnComboDropOpened(object? sender, EventArgs e)
    {
        if (sender is not System.Windows.Controls.ComboBox box)
            return;
        double width = Math.Max(48, box.ActualWidth);
        if (box.Template.FindName("DropPopup", box) is System.Windows.Controls.Primitives.Popup popup
            && popup.Child is FrameworkElement drop)
        {
            drop.MinWidth = width;
            drop.MaxWidth = width;
            drop.Width = width;
        }

        box.Dispatcher.BeginInvoke(() =>
        {
            double itemWidth = Math.Max(48, box.ActualWidth - 8);
            for (int i = 0; i < box.Items.Count; i++)
            {
                if (box.ItemContainerGenerator.ContainerFromIndex(i) is not System.Windows.Controls.ComboBoxItem item)
                    continue;
                item.MaxWidth = itemWidth;
                FitComboLines(item);
            }
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void FitComboLines(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock block && block.TextWrapping == TextWrapping.Wrap)
                FitComboLine(block);
            else
                FitComboLines(child);
        }
    }

    private void FitComboLine(TextBlock block)
    {
        double width = 0;
        if (FindParent<System.Windows.Controls.ComboBoxItem>(block) is { } item)
        {
            width = item.ActualWidth;
            if (!double.IsInfinity(item.MaxWidth) && item.MaxWidth > 0)
                width = width > 1 ? Math.Min(width, item.MaxWidth) : item.MaxWidth;
            width -= 22;
        }
        else if (FindParent<System.Windows.Controls.ComboBox>(block) is { } box)
        {
            width = box.ActualWidth - 44;
        }

        if (width < 48)
            return;
        if (double.IsNaN(block.MaxWidth) || Math.Abs(block.MaxWidth - width) > 0.5)
            block.MaxWidth = width;
    }

    private static T? FindParent<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T match)
                return match;
            node = VisualTreeHelper.GetParent(node);
        }

        return null;
    }

    private bool _allowClose;

    public void CloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_allowClose)
        {
            base.OnClosing(e);
            return;
        }

        if (_dirty)
        {
            var answer = System.Windows.MessageBox.Show(this,
                "Есть несохранённые изменения. Записать их?",
                "Zwmenu",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
                return;
            }

            if (answer == MessageBoxResult.Yes && !TrySave())
            {
                e.Cancel = true;
                return;
            }
        }

        StopHotkeyAssign();
        BootSound.StopPreview();
        e.Cancel = true;
        Hide();
    }
}
