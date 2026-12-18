using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    string _seatTicket = "";
    string _seatDraft = "";
    int _seatFill;

    void FillSeat()
    {
        DrawSeat();
        int gen = ++_seatFill;
        _ = Task.Run(() =>
        {
            try { SeatRoster.Pull(); } catch { /* остаётся местный запас */ }
            Dispatcher.BeginInvoke(() =>
            {
                if (gen != _seatFill || PageSeat.Visibility != Visibility.Visible)
                    return;
                DrawSeat();
            });
        });
    }

    void DrawSeat()
    {
        TrayPaint.HideBars(PageSeat);
        SeatHost.Children.Clear();
        SeatRoster.RememberMine();
        bool boss = SeatLock.CanManage;
        SeatHost.Children.Add(SeatHero(boss));
        var pair = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = SeatMineCard();
        var right = boss ? SeatIssueCard() : SeatGuestCard();
        Grid.SetColumn(right, 2);
        pair.Children.Add(left);
        pair.Children.Add(right);
        SeatHost.Children.Add(pair);
        if (boss)
            SeatHost.Children.Add(SeatListCard());
    }

    Border SeatHero(bool boss)
    {
        var body = new StackPanel();
        var top = new DockPanel { LastChildFill = true };
        var chip = TemplateTheme.Chip(boss ? "Босс" : "Этот ПК", soft: boss);
        chip.VerticalAlignment = VerticalAlignment.Center;
        chip.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(chip, Dock.Left);
        top.Children.Add(chip);
        top.Children.Add(new TextBlock
        {
            Text = boss ? "Главный компьютер" : "Доступ к программе",
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            VerticalAlignment = VerticalAlignment.Center
        });
        body.Children.Add(top);
        body.Children.Add(new TextBlock
        {
            Text = boss
                ? "С этого ПК выдаются и снимаются доступы. Остальные компьютеры только получают ключ."
                : "Добавлять и снимать компьютеры можно только на главном ПК, где лежит ключ подписи.",
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
        });
        return SeatCard(body, new Thickness(22, 18, 22, 18));
    }

    Border SeatMineCard()
    {
        var body = new StackPanel();
        body.Children.Add(SeatCaption("ID этого компьютера"));
        body.Children.Add(SeatIdText(SeatLock.SeatShown()));
        body.Children.Add(SeatFacts(SeatLock.Seat(), true));
        body.Children.Add(SeatHint("Один ПК это один доступ. Чужой файл сюда не подходит."));
        var copy = TemplateTheme.Pill("Скопировать ID", () =>
        {
            try { System.Windows.Clipboard.SetText(SeatLock.Seat()); } catch { /* буфер занят */ }
            Note("ID скопирован.");
        });
        copy.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        copy.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(copy);
        return SeatCard(body);
    }

    Border SeatIssueCard()
    {
        var body = new StackPanel();
        body.Children.Add(SeatCaption("Новый компьютер"));
        body.Children.Add(SeatHint("Вставь ID с закрытого ПК и выдай ключ. Ключ откроет только этот ID."));
        var add = TemplateTheme.Field();
        add.Margin = new Thickness(0, 10, 0, 0);
        add.MinHeight = 40;
        add.Text = _seatDraft;
        var preview = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        void PaintPreview()
        {
            preview.Children.Clear();
            string seat = SeatLock.Compact(add.Text);
            if (seat.Length != 32)
            {
                preview.Children.Add(SeatHint("После вставки ID здесь появятся имя ПК, модель, система, язык, дата и время."));
                return;
            }

            preview.Children.Add(SeatFacts(seat, false));
        }

        add.TextChanged += (_, _) =>
        {
            _seatDraft = add.Text;
            PaintPreview();
        };
        body.Children.Add(add);
        body.Children.Add(preview);
        PaintPreview();

        var issued = TemplateTheme.Field(true);
        issued.IsReadOnly = true;
        issued.MinHeight = 72;
        issued.TextWrapping = TextWrapping.Wrap;
        issued.Margin = new Thickness(0, 10, 0, 0);
        issued.Text = _seatTicket;
        issued.Visibility = _seatTicket.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        var give = TemplateTheme.Pill("Выдать ключ", () =>
        {
            string? ticket = SeatLock.Issue(add.Text, out string error);
            if (ticket == null)
            {
                Note(error);
                return;
            }

            _seatTicket = ticket;
            try { System.Windows.Clipboard.SetText(ticket); } catch { /* буфер занят */ }
            FillSeat();
            Note("Ключ скопирован. Передай его на тот компьютер.");
        }, accent: true);
        give.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        give.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(give);
        body.Children.Add(issued);

        if (_seatTicket.Length > 0)
        {
            var copy = TemplateTheme.Pill("Скопировать ключ", () =>
            {
                try { System.Windows.Clipboard.SetText(_seatTicket); } catch { /* буфер занят */ }
                Note("Ключ скопирован.");
            });
            copy.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
            copy.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(copy);
        }

        return SeatCard(body);
    }

    Border SeatGuestCard()
    {
        var body = new StackPanel();
        body.Children.Add(SeatCaption("Управление"));
        body.Children.Add(SeatHint("Этот компьютер не главный. Ключ выдаёт только ПК с меткой Босс."));
        return SeatCard(body);
    }

    Border SeatListCard()
    {
        var body = new StackPanel();
        var seats = SeatLock.KnownSeats();
        body.Children.Add(SeatCaption("Компьютеры: " + seats.Count));
        body.Children.Add(SeatHint("Главный компьютер снять нельзя. Остальные закрываются после новой политики."));

        foreach (string seat in seats)
        {
            bool mine = string.Equals(seat, SeatLock.Seat(), StringComparison.Ordinal);
            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 10, 0, 0) };
            if (!mine)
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
                    Note("Доступ снят. Когда тот компьютер получит новую политику, программа на нём закроется.");
                }, danger: true);
                drop.Margin = new Thickness(12, 0, 0, 0);
                drop.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(drop, Dock.Right);
                row.Children.Add(drop);
            }
            else
            {
                var mark = TemplateTheme.Chip("Босс", soft: true);
                mark.Margin = new Thickness(12, 0, 0, 0);
                mark.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(mark, Dock.Right);
                row.Children.Add(mark);
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var info = SeatRoster.Find(seat);
            text.Children.Add(new TextBlock
            {
                Text = info == null
                    ? (mine ? "Главный компьютер" : "Выданный компьютер")
                    : info.Name + (mine ? "  Босс" : ""),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
            });
            text.Children.Add(SeatIdText(ShownSeat(seat), 13));
            text.Children.Add(SeatFacts(seat, mine));
            row.Children.Add(text);

            body.Children.Add(new Border
            {
                Background = TemplateTheme.Brush(TemplateTheme.ListBg),
                BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12, 14, 12),
                Child = row
            });
        }

        var card = SeatCard(body);
        card.Margin = new Thickness(0, 14, 0, 0);
        return card;
    }

    static Border SeatCard(UIElement child, Thickness? padding = null) =>
        TemplateTheme.Frame(child, padding ?? new Thickness(18), 16);

    static TextBlock SeatCaption(string text) => new()
    {
        Text = text,
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
    };

    static TextBlock SeatHint(string text) => new()
    {
        Text = text,
        Margin = new Thickness(0, 6, 0, 0),
        FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
    };

    static TextBlock SeatIdText(string text, double size = 16) => new()
    {
        Text = text,
        Margin = new Thickness(0, 10, 0, 0),
        FontSize = size,
        FontFamily = new FontFamily("Consolas"),
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
    };

    static StackPanel SeatFacts(string seat, bool mine)
    {
        var box = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var card = mine ? SeatRoster.Collect() : SeatRoster.Find(seat);
        if (card == null)
        {
            box.Children.Add(SeatLine("Сведения", "Компьютер ещё не прислал имя, систему и время. Пусть он откроет новую Zwmenu."));
            return box;
        }

        box.Children.Add(SeatLine("Имя ПК", card.Name));
        box.Children.Add(SeatLine("Пользователь", card.User));
        box.Children.Add(SeatLine("Домен", card.Domain));
        box.Children.Add(SeatLine("Модель", card.Model));
        box.Children.Add(SeatLine("Процессор", card.Cpu));
        box.Children.Add(SeatLine("Память", card.Ram));
        box.Children.Add(SeatLine("Экран", card.Screen));
        box.Children.Add(SeatLine("Система", card.Os));
        box.Children.Add(SeatLine("Язык", card.Lang));
        box.Children.Add(SeatLine("Формат", card.Format));
        box.Children.Add(SeatLine("Регион", card.Region));
        box.Children.Add(SeatLine("Дата", card.Date));
        box.Children.Add(SeatLine("Время", card.Time));
        box.Children.Add(SeatLine("Пояс", card.Zone));
        box.Children.Add(SeatLine("Версия", card.Version));
        box.Children.Add(SeatLine("Связь", mine ? "этот компьютер" : SeatRoster.When(card.Seen)));
        return box;
    }

    static TextBlock SeatLine(string label, string value) => new()
    {
        Text = label + ": " + (string.IsNullOrWhiteSpace(value) ? "нет данных" : value),
        FontSize = 12.5,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 0),
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
    };

    static string ShownSeat(string seat) => seat.Length == 32
        ? seat[..4] + " " + seat[4..8] + " " + seat[8..12] + " " + seat[12..16] + " " + seat[16..20] + " " + seat[20..24] + " " + seat[24..28] + " " + seat[28..]
        : seat;
}
