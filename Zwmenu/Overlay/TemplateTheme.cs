using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>
/// ????? ?????????? ???? ????. ????? ?? UiTheme.Current (Signal Forge ? ??.).
/// ??? ??????? ?????: i3 ? ?????? GPU ?? ?????? ??????????.
/// </summary>
static class TemplateTheme
{
    public static Color BgDeep => UiTheme.Current.BgDeep;
    public static Color BgPanel => UiTheme.Current.BgPanel;
    public static Color BgTitle => UiTheme.Current.BgTitle;
    public static Color Fg => UiTheme.Current.Fg;
    public static Color FgDim => UiTheme.Current.FgDim;
    public static Color Border => UiTheme.Current.Border;
    public static Color ListBg => UiTheme.Current.ListBg;
    public static Color ListSel => UiTheme.Current.ListSel;
    public static Color BtnBg => UiTheme.Current.BtnBg;
    public static Color BtnHover => UiTheme.Current.BtnHover;
    public static Color Accent => UiTheme.Current.Accent;
    public static Color AccentHover => UiTheme.Current.AccentHover;
    public static Color AccentSoft => UiTheme.Current.AccentSoft;
    public static Color AccentText => UiTheme.Current.AccentText;
    public static Color Danger => UiTheme.Current.Danger;
    public static Color DangerHover => UiTheme.Current.DangerHover;
    public static Color StatusOk => UiTheme.Current.StatusOk;
    public static Color StatusWarn => UiTheme.Current.StatusWarn;
    public static Color GiveAccent => AccentText;

    static FontFamily UiFont => new(UiTheme.Current.FontUi);

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static void Hint(FrameworkElement el, string text)
    {
        ToolTipService.SetInitialShowDelay(el, 2000);
        ToolTipService.SetBetweenShowDelay(el, 1500);
        ToolTipService.SetShowDuration(el, 5000);
        el.ToolTip = new ToolTip
        {
            Content = text,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            Background = Brush(BgPanel),
            Foreground = Brush(Fg),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            FontFamily = UiFont,
            FontSize = 12,
            HasDropShadow = false
        };
    }

    public static System.Windows.Controls.Border Pill(string text, Action click, bool accent = false, bool danger = false, string? hint = null)
    {
        var fill = accent ? Accent : (danger ? Danger : BtnBg);
        var hover = accent ? AccentHover : (danger ? DangerHover : BtnHover);
        var fg = accent ? AccentText : Fg;
        var borderColor = accent
            ? Color.FromArgb(0x66, AccentText.R, AccentText.G, AccentText.B)
            : danger
                ? Color.FromArgb(0x88, 0xC8, 0x90, 0x90)
                : Border;
        var label = new TextBlock
        {
            Text = text,
            Foreground = Brush(fg),
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var border = new System.Windows.Controls.Border
        {
            Background = Brush(fill),
            BorderBrush = Brush(borderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTheme.Current.CornerPill),
            Padding = new Thickness(14, 7, 14, 7),
            Margin = new Thickness(0, 0, 6, 6),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = label,
            SnapsToDevicePixels = true
        };
        border.MouseEnter += (_, _) => border.Background = Brush(hover);
        border.MouseLeave += (_, _) => border.Background = Brush(fill);
        border.MouseLeftButtonUp += (_, _) =>
        {
            try { click(); } catch { /* ?????? ?? ????? ???? */ }
        };
        if (!string.IsNullOrWhiteSpace(hint))
            Hint(border, hint);
        return border;
    }

    public static TextBlock Glyph(string hex, double size = 16, bool accent = false, bool danger = false)
    {
        return new TextBlock
        {
            Text = char.ConvertFromUtf32(Convert.ToInt32(hex, 16)),
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            FontSize = size,
            Foreground = Brush(danger ? Fg : accent ? AccentText : Fg),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }

    public static System.Windows.Controls.Border IconBtn(
        string hex,
        Action click,
        string hint,
        bool accent = false,
        bool danger = false,
        double size = 38,
        double glyph = 16)
    {
        var look = new IconLook(accent, danger);
        var mark = Glyph(hex, glyph, accent, danger);
        var border = new System.Windows.Controls.Border
        {
            Width = size,
            Height = size,
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(11),
            Background = Brush(look.Fill),
            BorderBrush = Brush(look.Edge),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = mark,
            SnapsToDevicePixels = true,
            Tag = look
        };
        look.Paint = hover =>
        {
            border.Background = Brush(hover ? look.Hover : look.Fill);
            border.BorderBrush = Brush(look.On ? AccentText : look.Edge);
            mark.Foreground = Brush(look.On || accent ? AccentText : Fg);
        };
        border.MouseEnter += (_, _) => look.Paint(true);
        border.MouseLeave += (_, _) => look.Paint(false);
        border.MouseLeftButtonUp += (_, _) =>
        {
            try { click(); } catch { /* действие кнопки не должно ронять окно */ }
        };
        if (!string.IsNullOrWhiteSpace(hint))
        {
            Hint(border, hint);
            ToolTipService.SetInitialShowDelay(border, 280);
        }
        return border;
    }

    public static System.Windows.Controls.Border ValueChip(string text, Action click, string hint, double width = 48)
    {
        var label = new TextBlock
        {
            Text = text,
            Foreground = Brush(Fg),
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var fill = BtnBg;
        var border = new System.Windows.Controls.Border
        {
            Width = width,
            Height = 38,
            Margin = new Thickness(0, 0, 6, 0),
            CornerRadius = new CornerRadius(11),
            Background = Brush(fill),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Child = label,
            SnapsToDevicePixels = true
        };
        border.MouseEnter += (_, _) => border.Background = Brush(BtnHover);
        border.MouseLeave += (_, _) => border.Background = Brush(fill);
        border.MouseLeftButtonUp += (_, _) =>
        {
            try { click(); } catch { /* действие кнопки не должно ронять окно */ }
        };
        if (!string.IsNullOrWhiteSpace(hint))
        {
            Hint(border, hint);
            ToolTipService.SetInitialShowDelay(border, 280);
        }
        return border;
    }

    public static void SetGlyph(System.Windows.Controls.Border button, string hex)
    {
        if (button.Child is TextBlock text)
            text.Text = char.ConvertFromUtf32(Convert.ToInt32(hex, 16));
    }

    public static void SetChip(System.Windows.Controls.Border button, string text)
    {
        if (button.Child is TextBlock label)
            label.Text = text;
    }

    public static void MarkIcon(System.Windows.Controls.Border button, bool on)
    {
        if (button.Tag is not IconLook look)
            return;
        look.On = on;
        look.Paint(false);
    }

    sealed class IconLook
    {
        public IconLook(bool accent, bool danger)
        {
            Accented = accent;
            Fill = accent ? Accent : danger ? Danger : BtnBg;
            Hover = accent ? AccentHover : danger ? DangerHover : BtnHover;
            Edge = accent
                ? Color.FromArgb(0x66, AccentText.R, AccentText.G, AccentText.B)
                : danger
                    ? Color.FromArgb(0x88, 0xC8, 0x90, 0x90)
                    : Border;
        }

        public bool Accented { get; }
        public bool On;
        public Color Fill;
        public Color Hover;
        public Color Edge;
        public Action<bool> Paint = _ => { };
    }

    public static System.Windows.Controls.Border Frame(UIElement content, Thickness? padding = null, double? radius = null)
    {
        return new System.Windows.Controls.Border
        {
            Background = Brush(BgPanel),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(radius ?? UiTheme.Current.CornerPanel),
            Padding = padding ?? new Thickness(10),
            Child = content,
            SnapsToDevicePixels = true
        };
    }

    public static System.Windows.Controls.Border TitleBar(string title, MouseButtonEventHandler? drag = null)
    {
        var row = new DockPanel { LastChildFill = true };
        var mark = new System.Windows.Controls.Border
        {
            Width = 3,
            Margin = new Thickness(0, 2, 8, 2),
            Background = Brush(AccentText),
            CornerRadius = new CornerRadius(1.5),
            Opacity = 0.9
        };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = Brush(Fg),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = UiFont
        });

        var bar = new System.Windows.Controls.Border
        {
            Background = Brush(BgTitle),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 8, 10, 8),
            Child = row,
            Cursor = Cursors.SizeAll,
            SnapsToDevicePixels = true
        };
        if (drag != null)
            bar.MouseLeftButtonDown += drag;
        return bar;
    }

    public static System.Windows.Controls.Border Chip(string text, bool soft = false)
    {
        return new System.Windows.Controls.Border
        {
            Background = Brush(soft ? AccentSoft : BtnBg),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(UiTheme.Current.CornerChip),
            Padding = new Thickness(8, 3, 8, 3),
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brush(soft ? AccentText : FgDim),
                FontSize = 11,
                FontFamily = UiFont
            },
            SnapsToDevicePixels = true
        };
    }

    public static System.Windows.Controls.TextBox Field(bool multi = false)
    {
        var box = new System.Windows.Controls.TextBox
        {
            Background = Brush(ListBg),
            Foreground = Brush(Fg),
            CaretBrush = Brush(Fg),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7),
            FontFamily = UiFont,
            FontSize = 13
        };
        if (multi)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        }
        return box;
    }

    public static System.Windows.Controls.CheckBox Tick(string text)
    {
        var box = new System.Windows.Controls.CheckBox
        {
            Content = text,
            Foreground = Brush(Fg),
            FontFamily = UiFont,
            FontSize = 13,
            Cursor = Cursors.Hand,
            FocusVisualStyle = null
        };

        var mark = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        mark.SetValue(FrameworkElement.WidthProperty, 15.0);
        mark.SetValue(FrameworkElement.HeightProperty, 15.0);
        mark.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(3));
        mark.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new Thickness(1));
        mark.SetValue(System.Windows.Controls.Border.BorderBrushProperty, Brush(Border));
        mark.SetValue(System.Windows.Controls.Border.BackgroundProperty, Brush(ListBg));
        mark.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        mark.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 8, 0));
        mark.Name = "Mark";

        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetValue(TextBlock.TextProperty, "\u2713");
        glyph.SetValue(TextBlock.FontSizeProperty, 11.0);
        glyph.SetValue(TextBlock.ForegroundProperty, Brush(AccentText));
        glyph.SetValue(TextBlock.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        glyph.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetValue(TextBlock.MarginProperty, new Thickness(0, -1, 0, 0));
        glyph.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        glyph.Name = "Glyph";
        mark.AppendChild(glyph);

        var caption = new FrameworkElementFactory(typeof(ContentPresenter));
        caption.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        caption.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, System.Windows.Controls.Orientation.Horizontal);
        row.AppendChild(mark);
        row.AppendChild(caption);

        var template = new ControlTemplate(typeof(System.Windows.Controls.CheckBox)) { VisualTree = row };
        template.Triggers.Add(Checked());
        box.Template = template;
        return box;

        static Trigger Checked()
        {
            var trigger = new Trigger
            {
                Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
                Value = true
            };
            trigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "Glyph"));
            trigger.Setters.Add(new Setter(System.Windows.Controls.Border.BackgroundProperty, Brush(Accent), "Mark"));
            trigger.Setters.Add(new Setter(System.Windows.Controls.Border.BorderBrushProperty,
                Brush(Color.FromArgb(0xAA, AccentText.R, AccentText.G, AccentText.B)), "Mark"));
            return trigger;
        }
    }

    public static System.Windows.Controls.ListBox DarkList()
    {
        var list = new System.Windows.Controls.ListBox
        {
            Background = Brush(ListBg),
            Foreground = Brush(Fg),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            FontFamily = UiFont,
            FontSize = 13,
            Padding = new Thickness(2)
        };
        list.Resources[System.Windows.SystemColors.HighlightBrushKey] = Brush(ListSel);
        list.Resources[System.Windows.SystemColors.HighlightTextBrushKey] = Brush(Fg);
        list.Resources[System.Windows.SystemColors.InactiveSelectionHighlightBrushKey] = Brush(ListSel);
        list.Resources[System.Windows.SystemColors.InactiveSelectionHighlightTextBrushKey] = Brush(Fg);
        return list;
    }

    public static void StyleWindow(Window window) => ApplyChrome(window);

    /// <summary>?????? ???? ??? ????? ????? Windows. ???? ???????: ??????, ????????, ???????.</summary>
    public static void ApplyChrome(Window window, bool allowShadow = false)
    {
        if (window.GetValue(FrameReadyProperty) is true)
            return;
        window.SetValue(FrameReadyProperty, true);
        window.Background = Brush(BgDeep);
        window.Foreground = Brush(Fg);
        window.FontFamily = UiFont;
        window.WindowStyle = WindowStyle.None;
        window.BorderThickness = new Thickness(0);
        window.Effect = allowShadow ? SoftShadow() : null;
        if (PresentationSource.FromVisual(window) != null)
            MountFrame(window);
        else
            window.SourceInitialized += OnFrameReady;
    }

    /// <summary>?????? ???? ??????? ?? ????? ??????? ??????. ????? ????? ??? ???? ?? ????????????.</summary>
    public static void UseFrame(Window window, bool on)
    {
        window.SetValue(FitWorkProperty, on);
        if (window.GetValue(FrameBarProperty) is System.Windows.Controls.Border bar)
            bar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (window.GetValue(FrameShellProperty) is System.Windows.Controls.Border shell)
            shell.BorderThickness = on && window.WindowState != WindowState.Maximized
                ? new Thickness(1)
                : new Thickness(0);
        var chrome = WindowChrome.GetWindowChrome(window);
        if (chrome != null)
            chrome.ResizeBorderThickness = on && CanResize(window) ? new Thickness(6) : new Thickness(0);
    }

    public static DropShadowEffect SoftShadow()
    {
        var e = new DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 10,
            ShadowDepth = 2,
            Opacity = 0.28,
            Direction = 270,
            RenderingBias = RenderingBias.Performance
        };
        e.Freeze();
        return e;
    }

    static void OnFrameReady(object? sender, EventArgs e)
    {
        if (sender is not Window window)
            return;
        window.SourceInitialized -= OnFrameReady;
        MountFrame(window);
    }

    static void MountFrame(Window window)
    {
        if (window.GetValue(FrameBarProperty) is System.Windows.Controls.Border)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int policy = 1;
            DwmSetWindowAttribute(hwnd, 2, ref policy, 4);
            HwndSource.FromHwnd(hwnd)?.AddHook(WorkAreaHook);
        }

        const double barH = 36;
        if (!double.IsPositiveInfinity(window.MaxHeight))
            window.MaxHeight += barH;
        if (window.SizeToContent is SizeToContent.Manual or SizeToContent.Width)
        {
            if (window.Height > 0 && !double.IsNaN(window.Height))
                window.Height += barH;
            if (window.MinHeight > 0 && !double.IsPositiveInfinity(window.MinHeight))
                window.MinHeight += barH;
        }

        var body = window.Content as UIElement;
        window.Content = null;

        var title = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 8, 0),
            FontSize = 13,
            Foreground = Brush(Fg),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Window.Title)) { Source = window });

        var buttons = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        if (window.ShowInTaskbar && window.ResizeMode != ResizeMode.NoResize)
            buttons.Children.Add(FrameButton(MinMark(), "Свернуть", () => window.WindowState = WindowState.Minimized, false));
        if (CanResize(window))
        {
            var max = FrameButton(BoxMark(), "Развернуть", () =>
            {
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
            }, false);
            window.StateChanged += (_, _) =>
                Hint(max, window.WindowState == WindowState.Maximized ? "Вернуть размер" : "Развернуть");
            buttons.Children.Add(max);
        }

        buttons.Children.Add(FrameButton(CrossMark(), "Закрыть", window.Close, true));

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(buttons, 1);
        row.Children.Add(title);
        row.Children.Add(buttons);

        var bar = new System.Windows.Controls.Border
        {
            Height = barH,
            Background = Brush(BgTitle),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = row
        };
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject src && HasButton(src))
                return;
            if (e.ClickCount == 2 && CanResize(window))
            {
                window.WindowState = window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
                return;
            }

            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { window.DragMove(); }
                catch { /* ?????? ??? ????????? */ }
            }
        };

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        if (body != null)
            dock.Children.Add(body);

        var shell = new System.Windows.Controls.Border
        {
            Background = Brush(BgDeep),
            BorderBrush = Brush(Border),
            BorderThickness = new Thickness(1),
            Child = dock
        };
        window.SetValue(FrameBarProperty, bar);
        window.SetValue(FrameShellProperty, shell);
        window.Content = shell;
        window.StateChanged += (_, _) =>
        {
            if (window.GetValue(FitWorkProperty) is false)
                return;
            shell.BorderThickness = window.WindowState == WindowState.Maximized
                ? new Thickness(0)
                : new Thickness(1);
            var frame = WindowChrome.GetWindowChrome(window);
            if (frame != null)
                frame.ResizeBorderThickness = CanResize(window) && window.WindowState != WindowState.Maximized
                    ? new Thickness(6)
                    : new Thickness(0);
        };

        WindowChrome.SetWindowChrome(window, new WindowChrome
        {
            CaptionHeight = 0,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0),
            ResizeBorderThickness = CanResize(window) ? new Thickness(6) : new Thickness(0),
            UseAeroCaptionButtons = false,
            NonClientFrameEdges = NonClientFrameEdges.None
        });
    }

    static bool CanResize(Window window) =>
        window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;

    static bool HasButton(DependencyObject src)
    {
        for (DependencyObject? node = src; node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Button)
                return true;
        }

        return false;
    }

    static Button FrameButton(UIElement mark, string tip, Action act, bool close)
    {
        var face = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        face.SetBinding(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Button.Background))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.TemplatedParent)
        });
        var present = new FrameworkElementFactory(typeof(ContentPresenter));
        present.SetValue(ContentPresenter.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
        present.SetValue(ContentPresenter.VerticalAlignmentProperty, System.Windows.VerticalAlignment.Center);
        face.AppendChild(present);
        var btn = new Button
        {
            Width = 42,
            Height = 36,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Focusable = false,
            FocusVisualStyle = null,
            Content = mark,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = face }
        };
        Hint(btn, tip);
        btn.MouseEnter += (_, _) => btn.Background = Brush(close
            ? Color.FromArgb(0xE0, Danger.R, Danger.G, Danger.B)
            : Color.FromArgb(0x28, Fg.R, Fg.G, Fg.B));
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        btn.Click += (_, _) => act();
        return btn;
    }

    static UIElement MinMark() => new System.Windows.Controls.Border
    {
        Width = 10,
        Height = 2,
        Background = Brush(Fg),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        IsHitTestVisible = false
    };

    static UIElement BoxMark() => new System.Windows.Controls.Border
    {
        Width = 10,
        Height = 10,
        BorderBrush = Brush(Fg),
        BorderThickness = new Thickness(1.4),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        IsHitTestVisible = false
    };

    static UIElement CrossMark()
    {
        var grid = new Grid { Width = 10, Height = 10, IsHitTestVisible = false };
        grid.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = 1,
            Y1 = 1,
            X2 = 9,
            Y2 = 9,
            Stroke = Brush(Fg),
            StrokeThickness = 1.4
        });
        grid.Children.Add(new System.Windows.Shapes.Line
        {
            X1 = 9,
            Y1 = 1,
            X2 = 1,
            Y2 = 9,
            Stroke = Brush(Fg),
            StrokeThickness = 1.4
        });
        return grid;
    }

    static IntPtr WorkAreaHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != 0x0024)
            return IntPtr.Zero;
        if (HwndSource.FromHwnd(hwnd)?.RootVisual is not Window window)
            return IntPtr.Zero;
        if (window.GetValue(FitWorkProperty) is false)
            return IntPtr.Zero;
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, 2);
        if (monitor == IntPtr.Zero)
            return IntPtr.Zero;
        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
            return IntPtr.Zero;
        mmi.MaxPosition.X = Math.Abs(info.Work.Left - info.Monitor.Left);
        mmi.MaxPosition.Y = Math.Abs(info.Work.Top - info.Monitor.Top);
        mmi.MaxSize.X = Math.Abs(info.Work.Right - info.Work.Left);
        mmi.MaxSize.Y = Math.Abs(info.Work.Bottom - info.Work.Top);
        LeaveTaskbarEdge(ref mmi, info);
        mmi.MaxTrack.X = mmi.MaxSize.X;
        mmi.MaxTrack.Y = mmi.MaxSize.Y;
        Marshal.StructureToPtr(mmi, lParam, true);
        handled = true;
        return IntPtr.Zero;
    }

    static void LeaveTaskbarEdge(ref MinMaxInfo mmi, MonitorInfo info)
    {
        var state = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
        if ((ShAppBarMessage(4, ref state).ToInt64() & 1) == 0)
            return;
        const int gap = 2;
        bool found = false;
        for (uint edge = 0; edge <= 3; edge++)
        {
            var bar = new AppBarData
            {
                cbSize = Marshal.SizeOf<AppBarData>(),
                uEdge = edge,
                rc = info.Monitor
            };
            if (ShAppBarMessage(11, ref bar) == IntPtr.Zero)
                continue;
            found = true;
            CutTaskbarGap(ref mmi, edge, gap);
        }
        if (found)
            return;
        var pos = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
        if (ShAppBarMessage(5, ref pos) == IntPtr.Zero)
            return;
        CutTaskbarGap(ref mmi, pos.uEdge, gap);
    }

    static void CutTaskbarGap(ref MinMaxInfo mmi, uint edge, int gap)
    {
        if (edge == 3)
            mmi.MaxSize.Y = Math.Max(120, mmi.MaxSize.Y - gap);
        else if (edge == 1)
        {
            mmi.MaxPosition.Y += gap;
            mmi.MaxSize.Y = Math.Max(120, mmi.MaxSize.Y - gap);
        }
        else if (edge == 0)
        {
            mmi.MaxPosition.X += gap;
            mmi.MaxSize.X = Math.Max(160, mmi.MaxSize.X - gap);
        }
        else if (edge == 2)
            mmi.MaxSize.X = Math.Max(160, mmi.MaxSize.X - gap);
    }

    static readonly DependencyProperty FrameReadyProperty = DependencyProperty.RegisterAttached(
        "FrameReady", typeof(bool), typeof(TemplateTheme), new PropertyMetadata(false));

    static readonly DependencyProperty FrameBarProperty = DependencyProperty.RegisterAttached(
        "FrameBar", typeof(System.Windows.Controls.Border), typeof(TemplateTheme), new PropertyMetadata(null));

    static readonly DependencyProperty FrameShellProperty = DependencyProperty.RegisterAttached(
        "FrameShell", typeof(System.Windows.Controls.Border), typeof(TemplateTheme), new PropertyMetadata(null));

    static readonly DependencyProperty FitWorkProperty = DependencyProperty.RegisterAttached(
        "FitWork", typeof(bool), typeof(TemplateTheme), new PropertyMetadata(true));

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfo(IntPtr hwnd, ref MonitorInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHAppBarMessage")]
    static extern IntPtr ShAppBarMessage(uint message, ref AppBarData data);

    [StructLayout(LayoutKind.Sequential)]
    struct PointPx
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo
    {
        public PointPx Reserved;
        public PointPx MaxSize;
        public PointPx MaxPosition;
        public PointPx MinTrack;
        public PointPx MaxTrack;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RectPx
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo
    {
        public int cbSize;
        public RectPx Monitor;
        public RectPx Work;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AppBarData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RectPx rc;
        public int lParam;
    }
}
