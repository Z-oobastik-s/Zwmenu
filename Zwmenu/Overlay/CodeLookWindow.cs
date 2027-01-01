using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zwmenu.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using Orientation = System.Windows.Controls.Orientation;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Окно настройки вида редактора: шрифт, фон, цвета ролей.</summary>
sealed class CodeLookWindow : Window
{
    readonly string _lang;
    readonly ComboBox _scope = new();
    readonly ComboBox _font = new();
    readonly Slider _size = new() { Minimum = 10, Maximum = 36, TickFrequency = 1, IsSnapToTickEnabled = true };
    readonly TextBlock _sizeText = new();
    readonly CheckBox _wrap = TemplateTheme.Tick("Переносить длинные строки");
    readonly TextBox _back = TemplateTheme.Field();
    readonly TextBox _back2 = TemplateTheme.Field();
    readonly Slider _angle = new() { Minimum = 0, Maximum = 360, TickFrequency = 15 };
    readonly TextBox _text = TemplateTheme.Field();
    readonly StackPanel _roles = new();
    readonly Dictionary<string, RoleRow> _rows = new(StringComparer.OrdinalIgnoreCase);
    readonly Action _changed;
    CodeLook _edit = CodeLookStore.Night();
    bool _ready;

    public CodeLookWindow(string lang, Action changed)
    {
        _lang = string.IsNullOrWhiteSpace(lang) ? "text" : lang;
        _changed = changed;
        Title = "Вид редактора";
        Width = 560;
        Height = 720;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        TemplateTheme.ApplyChrome(this);

        var root = new DockPanel();
        var bar = TemplateTheme.TitleBar("Вид редактора", Drag);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(Hint("Можно задать общий вид или только для языка текущего файла. Цвет выбирается квадратом или кодом. Изменения сразу видны в редакторе и сохраняются при закрытии."));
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

        stack.Children.Add(Label("Шрифт"));
        FillFonts();
        stack.Children.Add(_font);
        stack.Children.Add(Label("Размер"));
        _sizeText.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _sizeText.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(_sizeText);
        stack.Children.Add(_size);
        _wrap.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(_wrap);

        stack.Children.Add(Label("Фон"));
        stack.Children.Add(RoleRow.PaintLine(_back, Preview));
        stack.Children.Add(Label("Второй цвет фона, если нужен градиент"));
        stack.Children.Add(RoleRow.PaintLine(_back2, Preview, "Второй цвет, если нужен градиент"));
        stack.Children.Add(Label("Поворот градиента"));
        stack.Children.Add(_angle);
        stack.Children.Add(Label("Обычный текст"));
        stack.Children.Add(RoleRow.PaintLine(_text, Preview));

        stack.Children.Add(Label("Роли в коде"));
        foreach (string id in CodeLookStore.RoleIds)
        {
            var row = new RoleRow(id, Preview);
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

        root.Children.Add(TrayPaint.HiddenScroll(stack));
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
        _font.LostFocus += (_, _) => Preview();
        _size.ValueChanged += (_, _) =>
        {
            _sizeText.Text = ((int)Math.Round(_size.Value)).ToString();
            Preview();
        };
        _wrap.Checked += (_, _) => Preview();
        _wrap.Unchecked += (_, _) => Preview();
        _angle.ValueChanged += (_, _) => Preview();
        _ready = true;
    }

    void WireColor(TextBox box)
    {
        box.LostFocus += (_, _) => Preview();
        box.MouseDoubleClick += (_, _) => PickColor(box);
        box.ToolTip = "Двойной щелчок открывает выбор цвета";
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { /* окно уже закрыто */ }
        }
    }

    void FillFonts()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase) { "Cascadia Mono" };
        foreach (var family in Fonts.SystemFontFamilies)
            names.Add(family.Source);
        foreach (string name in names)
            _font.Items.Add(name);
        CompareWindow.HideBars(_font);
        CompareWindow.HideBars(_scope);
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
        text.SetBinding(System.Windows.Documents.TextElement.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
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
        _back.Text = look.Back;
        _back2.Text = look.Back2;
        _angle.Value = look.BackAngle;
        _text.Text = look.Text;
        foreach (string id in CodeLookStore.RoleIds)
            _rows[id].Show(look.Role(id));
    }

    CodeLook ReadLook()
    {
        var look = _edit.Clone();
        look.Font = string.IsNullOrWhiteSpace(_font.Text) ? look.Font : _font.Text.Trim();
        look.Size = _size.Value;
        look.Wrap = _wrap.IsChecked == true;
        look.Back = _back.Text.Trim();
        look.Back2 = _back2.Text.Trim();
        look.BackAngle = _angle.Value;
        look.Text = _text.Text.Trim();
        foreach (string id in CodeLookStore.RoleIds)
            look.Roles[id] = _rows[id].Read();
        return look;
    }

    void Preview()
    {
        if (!_ready)
            return;
        Put(ReadLook(), persist: false);
        _changed();
    }

    void Save()
    {
        if (!_ready)
            return;
        Put(ReadLook(), persist: true);
        _changed();
    }

    internal static void PickColor(TextBox box)
    {
        using var dlg = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true
        };
        if (CodeLookStore.TryColor(box.Text, out var now))
            dlg.Color = System.Drawing.Color.FromArgb(now.R, now.G, now.B);
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            return;
        box.Text = CodeLookStore.Hex(System.Windows.Media.Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B));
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
            CodeHighlight.DropCache();
            _changed();
        }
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
        FontSize = 12
    };

    sealed class RoleRow
    {
        public StackPanel Root { get; } = new() { Margin = new Thickness(0, 0, 0, 8) };
        readonly TextBox _color = TemplateTheme.Field();
        readonly TextBox _color2 = TemplateTheme.Field();
        readonly CheckBox _bold;
        readonly CheckBox _italic;

        public RoleRow(string id, Action preview)
        {
            _bold = TemplateTheme.Tick("Жирный");
            _italic = TemplateTheme.Tick("Курсив");
            Root.Children.Add(new TextBlock
            {
                Text = CodeLookStore.RoleTitle(id),
                Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
                Margin = new Thickness(0, 0, 0, 4)
            });
            Root.Children.Add(RoleRow.PaintLine(_color, preview));
            _color2.Margin = new Thickness(0, 4, 0, 0);
            Root.Children.Add(RoleRow.PaintLine(_color2, preview, "Второй цвет, если нужен градиент"));
            var flags = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            flags.Children.Add(_bold);
            _italic.Margin = new Thickness(12, 0, 0, 0);
            flags.Children.Add(_italic);
            Root.Children.Add(flags);
            _bold.Checked += (_, _) => preview();
            _bold.Unchecked += (_, _) => preview();
            _italic.Checked += (_, _) => preview();
            _italic.Unchecked += (_, _) => preview();
        }

        internal static DockPanel PaintLine(TextBox box, Action preview, string? tip = null)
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
                Cursor = System.Windows.Input.Cursors.Hand,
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
            box.LostFocus += (_, _) => preview();
            swatch.MouseLeftButtonUp += (_, _) =>
            {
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
