using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Zwmenu.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using Orientation = System.Windows.Controls.Orientation;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Окно настройки вида редактора: шрифт, фон, цвета ролей и живой пример.</summary>
sealed class CodeLookWindow : Window
{
    readonly string _lang;
    readonly ComboBox _scope = new();
    readonly ComboBox _font = new();
    readonly Slider _size = new() { Minimum = 10, Maximum = 36, TickFrequency = 1, IsSnapToTickEnabled = true };
    readonly TextBlock _sizeText = new();
    readonly CheckBox _wrap = TemplateTheme.Tick("Переносить длинные строки");
    readonly CheckBox _game = TemplateTheme.Tick("Красить коды Minecraft в тексте");
    readonly TextBox _back = TemplateTheme.Field();
    readonly TextBox _back2 = TemplateTheme.Field();
    readonly Slider _angle = new() { Minimum = 0, Maximum = 360, TickFrequency = 15 };
    readonly TextBox _text = TemplateTheme.Field();
    readonly StackPanel _roles = new();
    readonly Dictionary<string, RoleRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    readonly TextBlock _sample = new() { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    readonly Border _sampleBox = new();
    readonly TextBlock _focus = new();
    readonly Action _changed;
    readonly DispatcherTimer _previewWait = new() { Interval = TimeSpan.FromMilliseconds(40) };
    static string[]? _fonts;
    CodeLook _edit = CodeLookStore.Night();
    bool _ready;
    string _focusRole = "Key";

    public CodeLookWindow(string lang, Action changed)
    {
        _lang = string.IsNullOrWhiteSpace(lang) ? "text" : lang;
        _changed = changed;
        Title = "Вид редактора";
        Width = 980;
        Height = 740;
        MinWidth = 860;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        TemplateTheme.ApplyChrome(this);

        var root = new DockPanel();
        var body = new DockPanel { Margin = new Thickness(16) };
        var preview = BuildPreview();
        DockPanel.SetDock(preview, Dock.Left);
        body.Children.Add(preview);

        var stack = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
        stack.Children.Add(Hint("Слева сразу видно, как будет выглядеть файл. Нажмите цветной квадрат, чтобы открыть палитру. Изменения сохраняются при закрытии."));
        stack.Children.Add(Label("Для каких файлов"));
        PaintCombo(_scope);
        PaintCombo(_font);
        _scope.Items.Add("Все файлы");
        _scope.Items.Add("Только " + CodeFiles.TitleOf(_lang));
        _scope.SelectedIndex = 0;
        _scope.SelectionChanged += (_, _) => LoadScope();
        stack.Children.Add(_scope);

        var presets = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        presets.Children.Add(TemplateTheme.Pill("Ночь", () => ApplyPreset(CodeLookStore.Night())));
        var paper = TemplateTheme.Pill("Бумага", () => ApplyPreset(CodeLookStore.Paper()));
        paper.Margin = new Thickness(8, 0, 0, 0);
        presets.Children.Add(paper);
        var contrast = TemplateTheme.Pill("Контраст", () => ApplyPreset(CodeLookStore.Contrast()));
        contrast.Margin = new Thickness(8, 0, 0, 0);
        presets.Children.Add(contrast);
        stack.Children.Add(presets);

        stack.Children.Add(Label("Шрифт: этим шрифтом пишется весь текст файла"));
        FillFonts();
        stack.Children.Add(_font);
        stack.Children.Add(Label("Размер"));
        _sizeText.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _sizeText.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(_sizeText);
        stack.Children.Add(_size);
        _wrap.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(_wrap);
        stack.Children.Add(Hint("Если перенос выключен, длинная строка остаётся одной линией."));

        if (CodeLookStore.UsesGameInk(_lang))
        {
            _game.Margin = new Thickness(0, 10, 0, 0);
            stack.Children.Add(_game);
            stack.Children.Add(Hint("Красный и другие яркие цвета в сообщениях берутся из самой записи, например <#ff5555>. Это не роль редактора. Если галочку снять, останется только цвет строки в кавычках."));
        }

        stack.Children.Add(Label("Фон окна редактора"));
        stack.Children.Add(RoleRow.PaintLine(_back, Preview));
        stack.Children.Add(Label("Второй цвет фона, если нужен градиент"));
        stack.Children.Add(RoleRow.PaintLine(_back2, Preview, "Второй цвет, если нужен градиент"));
        stack.Children.Add(Label("Поворот градиента фона"));
        stack.Children.Add(_angle);
        stack.Children.Add(Label("Обычный текст без своей роли"));
        stack.Children.Add(RoleRow.PaintLine(_text, Preview));

        stack.Children.Add(Label("Роли в коде"));
        foreach (string id in CodeLookStore.RolesFor(_lang))
        {
            var row = new RoleRow(id, Preview, MarkRole);
            _rows[id] = row;
            _roles.Children.Add(row.Root);
        }
        stack.Children.Add(_roles);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 8) };
        buttons.Children.Add(TemplateTheme.Pill("Сохранить", Save, accent: true));
        var reset = TemplateTheme.Pill("Сбросить", Reset);
        reset.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(reset);
        var close = TemplateTheme.Pill("Закрыть", Close);
        close.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(close);
        stack.Children.Add(buttons);

        body.Children.Add(TrayPaint.HiddenScroll(stack));
        root.Children.Add(body);
        Content = root;
        Closed += (_, _) =>
        {
            Save();
            _changed();
        };
        _edit = CodeLookStore.Book.Common.Clone();
        ShowLook(_edit);
        WireColor(_back);
        WireColor(_back2);
        WireColor(_text);
        _font.SelectionChanged += (_, _) => Preview();
        _size.ValueChanged += (_, _) =>
        {
            _sizeText.Text = ((int)Math.Round(_size.Value)).ToString();
            Preview();
        };
        _wrap.Checked += (_, _) => Preview();
        _wrap.Unchecked += (_, _) => Preview();
        _game.Checked += (_, _) => Preview();
        _game.Unchecked += (_, _) => Preview();
        _angle.ValueChanged += (_, _) => Preview();
        _previewWait.Tick += (_, _) =>
        {
            _previewWait.Stop();
            ApplyPreview();
        };
        _ready = true;
        MarkRole(CodeLookStore.RolesFor(_lang).Contains("Key") ? "Key" : CodeLookStore.RolesFor(_lang)[0]);
        PaintSample(ReadLook());
    }

    Border BuildPreview()
    {
        var box = new Border
        {
            Width = 340,
            Background = TemplateTheme.Brush(TemplateTheme.ListBg),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "Пример файла",
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        _focus.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _focus.TextWrapping = TextWrapping.Wrap;
        _focus.FontSize = 12;
        _focus.Margin = new Thickness(0, 0, 0, 8);
        stack.Children.Add(_focus);
        _sampleBox.Padding = new Thickness(10);
        _sampleBox.CornerRadius = new CornerRadius(8);
        _sampleBox.Child = _sample;
        stack.Children.Add(_sampleBox);
        stack.Children.Add(Hint("Цветной текст внутри кавычек ниже красится кодом Minecraft, а не ролью строки."));
        box.Child = stack;
        return box;
    }

    void MarkRole(string id)
    {
        _focusRole = id;
        _focus.Text = CodeLookStore.RoleTitle(id) + ". " + CodeLookStore.RoleHint(id);
        if (_ready)
            PaintSample(ReadLook());
    }

    void WireColor(TextBox box)
    {
        box.LostFocus += (_, _) => Preview();
        box.ToolTip = "Можно вписать код цвета или нажать квадрат слева";
    }

    void FillFonts()
    {
        _fonts ??= FontNames();
        foreach (string name in _fonts)
            _font.Items.Add(name);
        CompareWindow.HideBars(_font);
        CompareWindow.HideBars(_scope);
    }

    static string[] FontNames()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "Cascadia Mono" };
        foreach (var family in Fonts.SystemFontFamilies)
            names.Add(family.Source);
        return [.. names];
    }

    static void PaintCombo(ComboBox box)
    {
        box.Background = TemplateTheme.Brush(TemplateTheme.ListBg);
        box.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        box.BorderBrush = TemplateTheme.Brush(TemplateTheme.Border);
        box.MinHeight = 32;
        box.Padding = new Thickness(10, 6, 10, 6);
        var item = new Style(typeof(ComboBoxItem));
        item.Setters.Add(new Setter(Control.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.Fg)));
        item.Setters.Add(new Setter(Control.BackgroundProperty, TemplateTheme.Brush(TemplateTheme.ListBg)));
        item.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 10, 6)));
        box.ItemContainerStyle = item;
        box.Resources[SystemColors.WindowBrushKey] = TemplateTheme.Brush(TemplateTheme.ListBg);
        box.Resources[SystemColors.WindowTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        box.Resources[SystemColors.HighlightBrushKey] = TemplateTheme.Brush(Color.FromRgb(0x1E, 0x3A, 0x36));
        box.Resources[SystemColors.HighlightTextBrushKey] = TemplateTheme.Brush(TemplateTheme.Fg);
        box.Template = DarkComboTemplate();
    }

    static ControlTemplate DarkComboTemplate()
    {
        var template = new ControlTemplate(typeof(ComboBox));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var toggle = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.ToggleButton));
        toggle.SetValue(System.Windows.Controls.Primitives.ToggleButton.FocusableProperty, false);
        toggle.SetValue(System.Windows.Controls.Primitives.ToggleButton.ClickModeProperty, ClickMode.Press);
        toggle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("IsDropDownOpen")
        {
            Mode = System.Windows.Data.BindingMode.TwoWay,
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        toggle.SetBinding(Control.BackgroundProperty, new System.Windows.Data.Binding("Background")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        toggle.SetBinding(Control.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        var toggleTemplate = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        toggleTemplate.VisualTree = border;
        toggle.SetValue(Control.TemplateProperty, toggleTemplate);

        var text = new FrameworkElementFactory(typeof(ContentPresenter));
        text.SetValue(UIElement.IsHitTestVisibleProperty, false);
        text.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("SelectionBoxItem")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        text.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 6, 28, 6));
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetBinding(TextElement.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });

        var arrow = new FrameworkElementFactory(typeof(TextBlock));
        arrow.SetValue(TextBlock.TextProperty, "▾");
        arrow.SetValue(TextBlock.ForegroundProperty, TemplateTheme.Brush(TemplateTheme.FgDim));
        arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Right);
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 12, 0));
        arrow.SetValue(UIElement.IsHitTestVisibleProperty, false);

        var popup = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup));
        popup.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, System.Windows.Controls.Primitives.PlacementMode.Bottom);
        popup.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty, new System.Windows.Data.Binding("IsDropDownOpen")
        {
            RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        var drop = new FrameworkElementFactory(typeof(Border));
        drop.SetValue(Border.BackgroundProperty, TemplateTheme.Brush(TemplateTheme.ListBg));
        drop.SetValue(Border.BorderBrushProperty, TemplateTheme.Brush(TemplateTheme.Border));
        drop.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        drop.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        drop.SetValue(FrameworkElement.MaxHeightProperty, 280.0);
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        var items = new FrameworkElementFactory(typeof(ItemsPresenter));
        scroll.AppendChild(items);
        drop.AppendChild(scroll);
        popup.AppendChild(drop);

        grid.AppendChild(toggle);
        grid.AppendChild(text);
        grid.AppendChild(arrow);
        grid.AppendChild(popup);
        template.VisualTree = grid;
        return template;
    }

    void LoadScope()
    {
        if (_scope.SelectedIndex <= 0)
            _edit = CodeLookStore.Book.Common.Clone();
        else if (CodeLookStore.Book.ByLang.TryGetValue(_lang, out var extra))
            _edit = extra.Clone();
        else
            _edit = CodeLookStore.For(_lang);
        ShowLook(_edit);
        if (_ready)
            PaintSample(ReadLook());
    }

    void ShowLook(CodeLook look)
    {
        _font.IsEditable = false;
        _font.SelectedItem = look.Font;
        if (_font.SelectedItem == null)
        {
            _font.Items.Add(look.Font);
            _font.SelectedItem = look.Font;
        }
        _size.Value = look.Size;
        _sizeText.Text = ((int)Math.Round(look.Size)).ToString();
        _wrap.IsChecked = look.Wrap;
        _game.IsChecked = look.GameInk;
        _back.Text = look.Back;
        _back2.Text = look.Back2;
        _angle.Value = look.BackAngle;
        _text.Text = look.Text;
        foreach (var pair in _rows)
            pair.Value.Show(look.Role(pair.Key));
        _focus.Text = CodeLookStore.RoleTitle(_focusRole) + ". " + CodeLookStore.RoleHint(_focusRole);
    }

    CodeLook ReadLook()
    {
        var look = _edit.Clone();
        look.Font = string.IsNullOrWhiteSpace(_font.Text) ? look.Font : _font.Text.Trim();
        look.Size = _size.Value;
        look.Wrap = _wrap.IsChecked == true;
        look.GameInk = CodeLookStore.UsesGameInk(_lang) ? _game.IsChecked == true : _edit.GameInk;
        look.Back = _back.Text.Trim();
        look.Back2 = _back2.Text.Trim();
        look.BackAngle = _angle.Value;
        look.Text = _text.Text.Trim();
        foreach (var pair in _rows)
            look.Roles[pair.Key] = pair.Value.Read();
        return look;
    }

    void Preview()
    {
        if (!_ready)
            return;
        _previewWait.Stop();
        _previewWait.Start();
    }

    void ApplyPreview()
    {
        if (!_ready)
            return;
        var look = ReadLook();
        Put(look, persist: false);
        PaintSample(look);
        _changed();
    }

    void Save()
    {
        if (!_ready)
            return;
        _previewWait.Stop();
        Put(ReadLook(), persist: true);
        _changed();
    }

    internal static void PickColor(TextBox box)
    {
        var win = new CodeColorPickWindow(box.Text)
        {
            Owner = Window.GetWindow(box)
        };
        if (win.ShowDialog() != true)
            return;
        box.Text = win.Hex;
        box.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
    }

    void Reset()
    {
        ApplyPreset(CodeLookStore.Night());
        if (_scope.SelectedIndex > 0)
            CodeLookStore.Book.ByLang.Remove(_lang);
        Save();
    }

    void ApplyPreset(CodeLook look)
    {
        _edit = look.Clone();
        ShowLook(_edit);
        Preview();
    }

    void Put(CodeLook look, bool persist)
    {
        var book = CodeLookStore.Book;
        if (_scope.SelectedIndex <= 0)
            book.Common = look;
        else
            book.ByLang[_lang] = look;
        if (persist)
            CodeLookStore.Save(book);
        else
        {
            CodeLookStore.Touch();
            _changed();
        }
    }

    void PaintSample(CodeLook look)
    {
        _sample.FontSize = Math.Clamp(look.Size, 11, 18);
        _sampleBox.Background = CodeLookStore.BackBrush(look);
        _sample.Inlines.Clear();
        AddSample("# пауза 200", look, "Comment");
        _sample.Inlines.Add(new LineBreak());
        AddSample("click-cooldown-ms", look, "Key");
        AddSample(": ", look, "Punct");
        AddSample("200", look, "Number");
        _sample.Inlines.Add(new LineBreak());
        AddSample("default-menu", look, "Key");
        AddSample(": ", look, "Punct");
        AddSample("menu", look, "Value");
        _sample.Inlines.Add(new LineBreak());
        AddSample("cancel-empty-clicks", look, "Key");
        AddSample(": ", look, "Punct");
        AddSample("true", look, "Keyword");
        _sample.Inlines.Add(new LineBreak());
        AddSample("name", look, "Key");
        AddSample(": ", look, "Punct");
        AddSample("\"Zwmenu\"", look, "String");
        _sample.Inlines.Add(new LineBreak());
        AddSample("msg", look, "Key");
        AddSample(": ", look, "Punct");
        if (look.GameInk && CodeLookStore.UsesGameInk(_lang))
        {
            AddSample("\"", look, "String");
            foreach (var piece in McInk.Preview("<#ff5555>Нет прав</#ff5555>"))
            {
                _sample.Inlines.Add(new Run(piece.Text)
                {
                    Foreground = piece.Painted
                        ? TemplateTheme.Brush(Color.FromRgb(piece.R, piece.G, piece.B))
                        : CodeLookStore.TextBrush(look)
                });
            }
            AddSample("\"", look, "String");
        }
        else
            AddSample("\"<#ff5555>Нет прав</#ff5555>\"", look, "String");
    }

    void AddSample(string text, CodeLook look, string role)
    {
        var paint = look.Role(role);
        var run = new Run(text)
        {
            Foreground = CodeLookStore.BrushOf(paint, look.BackAngle),
            FontWeight = paint.Bold || role == _focusRole ? FontWeights.Bold : FontWeights.Normal,
            FontStyle = paint.Italic ? FontStyles.Italic : FontStyles.Normal
        };
        if (role == _focusRole)
            run.Background = TemplateTheme.Brush(Color.FromArgb(0x55, 0x1E, 0x3A, 0x36));
        _sample.Inlines.Add(run);
    }

    static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        Margin = new Thickness(0, 10, 0, 4),
        FontSize = 12
    };

    static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        FontSize = 12,
        Margin = new Thickness(0, 6, 0, 0)
    };

    sealed class RoleRow
    {
        public StackPanel Root { get; } = new() { Margin = new Thickness(0, 0, 0, 10) };
        readonly TextBox _color = TemplateTheme.Field();
        readonly TextBox _color2 = TemplateTheme.Field();
        readonly CheckBox _bold;
        readonly CheckBox _italic;

        public RoleRow(string id, Action preview, Action<string> focus)
        {
            _bold = TemplateTheme.Tick("Жирный");
            _italic = TemplateTheme.Tick("Курсив");
            var title = new TextBlock
            {
                Text = CodeLookStore.RoleTitle(id),
                Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
                Margin = new Thickness(0, 0, 0, 2),
                Cursor = Cursors.Hand
            };
            title.MouseLeftButtonUp += (_, _) => focus(id);
            var head = new DockPanel();
            var flags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            flags.Children.Add(_bold);
            _italic.Margin = new Thickness(10, 0, 0, 0);
            flags.Children.Add(_italic);
            DockPanel.SetDock(flags, Dock.Right);
            head.Children.Add(flags);
            head.Children.Add(title);
            Root.Children.Add(head);
            Root.Children.Add(new TextBlock
            {
                Text = CodeLookStore.RoleHint(id),
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Margin = new Thickness(0, 2, 0, 4)
            });
            Root.Children.Add(RoleRow.PaintLine(_color, preview, focus, id));
            _color2.Margin = new Thickness(0, 4, 0, 0);
            Root.Children.Add(RoleRow.PaintLine(_color2, preview, focus, id, "Второй цвет, если нужен градиент"));
            _bold.Checked += (_, _) => { focus(id); preview(); };
            _bold.Unchecked += (_, _) => { focus(id); preview(); };
            _italic.Checked += (_, _) => { focus(id); preview(); };
            _italic.Unchecked += (_, _) => { focus(id); preview(); };
        }

        internal static DockPanel PaintLine(TextBox box, Action preview, string? tip = null) =>
            PaintLine(box, preview, null, "", tip);

        static DockPanel PaintLine(TextBox box, Action preview, Action<string>? focus, string id, string? tip = null)
        {
            var row = new DockPanel { Margin = box.Margin };
            box.Margin = new Thickness(0);
            var swatch = new Border
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 8, 0),
                CornerRadius = new CornerRadius(6),
                BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                ToolTip = tip ?? "Нажмите, чтобы выбрать цвет"
            };
            void Paint()
            {
                if (CodeLookStore.TryColor(box.Text, out var color))
                    swatch.Background = TemplateTheme.Brush(color);
                else
                    swatch.Background = Brushes.Transparent;
            }

            Paint();
            box.TextChanged += (_, _) => Paint();
            box.GotFocus += (_, _) => focus?.Invoke(id);
            box.LostFocus += (_, _) => preview();
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                focus?.Invoke(id);
                CodeLookWindow.PickColor(box);
                preview();
            };
            DockPanel.SetDock(swatch, Dock.Left);
            row.Children.Add(swatch);
            row.Children.Add(box);
            return row;
        }

        public void Show(CodePaint paint)
        {
            _color.Text = paint.Color;
            _color2.Text = paint.Color2;
            _bold.IsChecked = paint.Bold;
            _italic.IsChecked = paint.Italic;
        }

        public CodePaint Read() => new()
        {
            Color = _color.Text.Trim(),
            Color2 = _color2.Text.Trim(),
            Bold = _bold.IsChecked == true,
            Italic = _italic.IsChecked == true
        };
    }
}
