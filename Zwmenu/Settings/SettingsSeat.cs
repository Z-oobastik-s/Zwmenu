using System.Windows;
using System.Windows.Controls;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    void FillSeat()
    {
        TrayPaint.HideBars(PageSeat);
        SeatHost.Children.Clear();
        SeatHost.Children.Add(Hint("ID этого компьютера. Один ПК это один доступ. Файл presence.id сюда не подходит: его можно скопировать."));
        var id = TemplateTheme.Field();
        id.Text = SeatLock.SeatShown();
        id.IsReadOnly = true;
        id.Margin = new Thickness(0, 0, 0, 8);
        SeatHost.Children.Add(id);
        SeatHost.Children.Add(TemplateTheme.Pill("Скопировать ID", () =>
        {
            try { System.Windows.Clipboard.SetText(SeatLock.Seat()); } catch { /* буфер занят */ }
            Note("ID скопирован.");
        }));

        if (!SeatLock.CanManage)
        {
            SeatHost.Children.Add(Hint("Добавлять компьютеры можно только на ПК владельца, где лежит ключ подписи."));
            return;
        }

        SeatHost.Children.Add(Hint("Вставь ID с закрытого компьютера и нажми «Выдать ключ». Ключ привязан к этому ID, на другом ПК он не откроется."));
        var add = TemplateTheme.Field();
        add.Margin = new Thickness(0, 8, 0, 8);
        SeatHost.Children.Add(add);
        var issued = TemplateTheme.Field(true);
        issued.IsReadOnly = true;
        issued.Height = 72;
        issued.TextWrapping = TextWrapping.Wrap;
        issued.Margin = new Thickness(0, 8, 0, 8);
        SeatHost.Children.Add(TemplateTheme.Pill("Выдать ключ", () =>
        {
            string? ticket = SeatLock.Issue(add.Text, out string error);
            if (ticket == null)
            {
                Note(error);
                return;
            }

            issued.Text = ticket;
            try { System.Windows.Clipboard.SetText(ticket); } catch { /* буфер занят */ }
            FillSeat();
            Note("Ключ скопирован. Передай его на тот компьютер.");
        }, accent: true));
        SeatHost.Children.Add(issued);

        SeatHost.Children.Add(Hint("Уже выданные компьютеры."));
        foreach (string seat in SeatLock.KnownSeats())
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            string shown = seat.Length == 32
                ? seat[..4] + " " + seat[4..8] + " " + seat[8..12] + " " + seat[12..16] + " " + seat[16..20] + " " + seat[20..24] + " " + seat[24..28] + " " + seat[28..]
                : seat;
            row.Children.Add(new TextBlock
            {
                Text = shown + (string.Equals(seat, SeatLock.Seat(), StringComparison.Ordinal) ? "  этот ПК" : ""),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
            });
            if (!string.Equals(seat, SeatLock.Seat(), StringComparison.Ordinal))
            {
                string capture = seat;
                var drop = TemplateTheme.Pill("Снять", () =>
                {
                    if (!SeatLock.Revoke(capture, out string error))
                    {
                        Note(error);
                        return;
                    }

                    FillSeat();
                    Note("Доступ снят. Когда тот компьютер получит новую политику, программа на нём закроется и старый ключ больше не откроет её.");
                }, danger: true);
                DockPanel.SetDock(drop, Dock.Right);
                row.Children.Add(drop);
            }

            SeatHost.Children.Add(row);
        }
    }

    static TextBlock Hint(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        FontSize = 12.5,
        Margin = new Thickness(0, 10, 0, 8)
    };
}
