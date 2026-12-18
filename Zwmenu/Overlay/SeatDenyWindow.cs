using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zwmenu.Services;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Окно отказа: программа на этом компьютере не запускается.</summary>
sealed class SeatDenyWindow : Window
{
    readonly TextBox _ticket = TemplateTheme.Field();
    readonly TextBlock _note = new()
    {
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        FontSize = 13
    };

    public bool Unlocked { get; private set; }

    public SeatDenyWindow()
    {
        Title = "Zwmenu";
        Width = 520;
        Height = 470;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        TemplateTheme.StyleWindow(this);
        Background = TemplateTheme.Brush(TemplateTheme.BgDeep);

        var root = new StackPanel { Margin = new Thickness(22) };
        root.Children.Add(new TextBlock
        {
            Text = "Несанкционированный доступ",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(new TextBlock
        {
            Text = "Напиши владельцу t.me/Zoobastiks. Пошёл нахуй xD",
            Margin = new Thickness(0, 10, 0, 14),
            FontSize = 14,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(new TextBlock
        {
            Text = "ID этого компьютера. Один ПК это один доступ.",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap
        });
        var id = new TextBox
        {
            Text = SeatLock.SeatShown(),
            IsReadOnly = true,
            Margin = new Thickness(0, 6, 0, 8),
            FontSize = 14
        };
        root.Children.Add(id);
        var copy = TemplateTheme.Pill("Скопировать ID", () =>
        {
            try { System.Windows.Clipboard.SetText(SeatLock.Seat()); } catch { /* буфер занят */ }
            _note.Text = "ID скопирован.";
        });
        root.Children.Add(copy);
        root.Children.Add(new TextBlock
        {
            Text = "Если владелец прислал ключ, вставь его сюда.",
            Margin = new Thickness(0, 14, 0, 6),
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap
        });
        _ticket.Margin = new Thickness(0, 0, 0, 8);
        root.Children.Add(_ticket);
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        row.Children.Add(TemplateTheme.Pill("Открыть", TryUnlock, accent: true));
        row.Children.Add(TemplateTheme.Pill("Проверить обновление", () => AppUpdate.CheckSoon(manual: true)));
        row.Children.Add(TemplateTheme.Pill("Закрыть", Close));
        root.Children.Add(row);
        root.Children.Add(_note);
        Content = root;
        Loaded += (_, _) => AppUpdate.CheckSoon(manual: false);
    }

    void TryUnlock()
    {
        if (SeatLock.TryActivate(_ticket.Text, out string error))
        {
            Unlocked = true;
            Close();
            return;
        }

        _note.Text = error;
    }
}
