using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Zwmenu.Overlay;

/// <summary>Свои окна вопроса и сообщения редактора в теме Zwmenu.</summary>
sealed class CodeAskWindow : Window
{
    public MessageBoxResult Answer { get; private set; } = MessageBoxResult.Cancel;

    CodeAskWindow(Window owner, string title, string text, bool saveAsk)
    {
        Owner = owner;
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        MinWidth = 400;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        TemplateTheme.StyleWindow(this);

        var body = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        body.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });

        var row = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        if (saveAsk)
        {
            row.Children.Add(TemplateTheme.Pill("Сохранить", () => CloseWith(MessageBoxResult.Yes), accent: true, hint: "Enter"));
            row.Children.Add(TemplateTheme.Pill("Не сохранять", () => CloseWith(MessageBoxResult.No)));
            row.Children.Add(TemplateTheme.Pill("Отмена", () => CloseWith(MessageBoxResult.Cancel), hint: "Escape"));
        }
        else
        {
            row.Children.Add(TemplateTheme.Pill("Понятно", () => CloseWith(MessageBoxResult.OK), accent: true, hint: "Enter"));
        }
        body.Children.Add(row);
        Content = body;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseWith(saveAsk ? MessageBoxResult.Cancel : MessageBoxResult.OK);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                CloseWith(saveAsk ? MessageBoxResult.Yes : MessageBoxResult.OK);
                e.Handled = true;
            }
        };
    }

    void CloseWith(MessageBoxResult answer)
    {
        Answer = answer;
        try { DialogResult = answer != MessageBoxResult.Cancel; }
        catch { Close(); }
    }

    public static MessageBoxResult AskSave(Window owner, string name)
    {
        string file = string.IsNullOrWhiteSpace(name) ? "Новый файл" : name;
        var win = new CodeAskWindow(owner, "Сохранить файл", "В файле «" + file + "» есть несохранённые правки. Записать их на диск?", saveAsk: true);
        win.ShowDialog();
        return win.Answer;
    }

    public static void Note(Window owner, string title, string text)
    {
        var win = new CodeAskWindow(owner, title, text, saveAsk: false);
        win.ShowDialog();
    }
}
