using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Своё меню часов. Системная белая колонка и съехавшие пункты сюда не попадают.</summary>
sealed class ClockMenuFlyout : Window
{
    bool _closing;

    public ClockMenuFlyout(IReadOnlyList<(string Title, Action Click)> items)
    {
        Title = "Меню часов";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowActivated = true;

        var stack = new StackPanel { MinWidth = 168 };
        foreach (var item in items)
        {
            var row = Row(item.Title, item.Click);
            stack.Children.Add(row);
        }

        Content = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6),
            Child = stack
        };

        Closing += (_, _) => _closing = true;
        Deactivated += (_, _) => CloseSafe();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CloseSafe();
        };
    }

    public void CloseSafe()
    {
        if (_closing)
            return;
        _closing = true;
        try { Close(); }
        catch { /* окно уже закрывается, второй Close роняет программу */ }
    }

    public void PlaceAtCursor()
    {
        var mouse = System.Windows.Forms.Control.MousePosition;
        double scale = TrayPaint.ScaleAt(mouse.X, mouse.Y);
        Left = mouse.X / scale + 4;
        Top = mouse.Y / scale + 4;
        var work = SystemParameters.WorkArea;
        UpdateLayout();
        double width = ActualWidth > 1 ? ActualWidth : 180;
        double height = ActualHeight > 1 ? ActualHeight : 180;
        if (Left + width > work.Right)
            Left = work.Right - width;
        if (Top + height > work.Bottom)
            Top = work.Bottom - height;
        if (Left < work.Left)
            Left = work.Left;
        if (Top < work.Top)
            Top = work.Top;
    }

    Border Row(string title, Action click)
    {
        var label = new TextBlock
        {
            Text = title,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontFamily = new FontFamily(UiTheme.Current.FontUi),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 7, 16, 7),
            Margin = new Thickness(0, 1, 0, 1),
            Cursor = Cursors.Hand,
            Child = label
        };
        row.MouseEnter += (_, _) => row.Background = TemplateTheme.Brush(TemplateTheme.BtnHover);
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            CloseSafe();
            click();
        };
        return row;
    }
}
