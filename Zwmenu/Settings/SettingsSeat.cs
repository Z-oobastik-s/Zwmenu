using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Zwmenu.Overlay;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    string _seatTicket = "";
    string _seatDraft = "";
    int _seatFill;
    readonly HashSet<string> _seatOpen = new(StringComparer.Ordinal);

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
        var pair = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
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
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            VerticalAlignment = VerticalAlignment.Center
        });
        body.Children.Add(top);
        body.Children.Add(new TextBlock
        {
            Text = boss
                ? "С этого ПК выдаются и снимаются доступы. Сведения о машине спрятаны, их можно раскрыть."
                : "Добавлять и снимать компьютеры можно только на главном ПК, где лежит ключ подписи.",
            Margin = new Thickness(0, 6, 0, 0),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
        });
        return SeatCard(body, new Thickness(18, 14, 18, 14));
    }

    Border SeatMineCard()
    {
        var mine = SeatRoster.Collect();
        var body = new StackPanel();
        body.Children.Add(SeatCaption("ID этого компьютера"));
        body.Children.Add(SeatIdText(SeatLock.SeatShown(), 15));
        body.Children.Add(SeatLeaf(
            "mine",
            mine.Name,
            SeatBrief(mine, true),
            SeatFactsSheet(SeatLock.Seat(), true)));
        var copy = TemplateTheme.Pill("Скопировать ID", () =>
        {
            try { System.Windows.Clipboard.SetText(SeatLock.Seat()); } catch { /* буфер занят */ }
            Note("ID скопирован.");
        });
        copy.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        copy.Margin = new Thickness(0, 10, 0, 0);
        body.Children.Add(copy);
        return SeatCard(body);
    }

    Border SeatIssueCard()
    {
        var body = new StackPanel();
        body.Children.Add(SeatCaption("Новый компьютер"));
        body.Children.Add(SeatHint("Вставь ID и сверь машину. Ключ откроет только этот ID."));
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
                preview.Children.Add(SeatHint("После вставки ID здесь появится короткая карточка. Её можно раскрыть."));
                return;
            }

            var info = SeatRoster.Find(seat);
            preview.Children.Add(SeatLeaf(
                "preview",
                info?.Name ?? "Компьютер",
                info == null ? "Сведений ещё нет" : SeatBrief(info, false),
                SeatFactsSheet(seat, false)));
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
        body.Children.Add(SeatHint("Нажми на строку, чтобы раскрыть сведения. Главный компьютер снять нельзя."));

        foreach (string seat in seats)
        {
            bool mine = string.Equals(seat, SeatLock.Seat(), StringComparison.Ordinal);
            var info = mine ? SeatRoster.Collect() : SeatRoster.Find(seat);
            var row = new DockPanel { LastChildFill = true };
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
                drop.Margin = new Thickness(10, 2, 0, 0);
                drop.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(drop, Dock.Right);
                row.Children.Add(drop);
            }
            else
            {
                var mark = TemplateTheme.Chip("Босс", soft: true);
                mark.Margin = new Thickness(10, 6, 0, 0);
                mark.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(mark, Dock.Right);
                row.Children.Add(mark);
            }

            row.Children.Add(SeatLeaf(
                seat,
                info == null ? (mine ? "Главный компьютер" : "Выданный компьютер") : info.Name,
                info == null ? ShortSeat(seat) + ", сведений ещё нет" : ShortSeat(seat) + ", " + SeatBrief(info, mine),
                SeatFactsSheet(seat, mine),
                inset: false));

            body.Children.Add(new Border
            {
                Background = TemplateTheme.Brush(TemplateTheme.ListBg),
                BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 8, 0, 0),
                Child = row
            });
        }

        var card = SeatCard(body);
        card.Margin = new Thickness(0, 12, 0, 0);
        return card;
    }

    UIElement SeatLeaf(string key, string title, string brief, UIElement sheet, bool inset = true)
    {
        bool open = _seatOpen.Contains(key);
        var root = new StackPanel { Margin = inset ? new Thickness(0, 8, 0, 0) : new Thickness(0) };
        var chevron = SeatChevron(open);
        var head = new DockPanel
        {
            LastChildFill = true,
            Cursor = Cursors.Hand,
            Background = Brushes.Transparent,
            MinHeight = 36
        };
        DockPanel.SetDock(chevron, Dock.Right);
        head.Children.Add(chevron);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
        });
        labels.Children.Add(new TextBlock
        {
            Text = brief,
            Margin = new Thickness(0, 2, 0, 0),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
        });
        head.Children.Add(labels);

        var scale = new ScaleTransform(1, open ? 1 : 0.92);
        var slide = new TranslateTransform(0, open ? 0 : -10);
        var pose = new TransformGroup();
        pose.Children.Add(scale);
        pose.Children.Add(slide);
        sheet.RenderTransform = pose;
        sheet.RenderTransformOrigin = new Point(0.5, 0);

        var leaf = new Border
        {
            ClipToBounds = true,
            Height = open ? double.NaN : 0,
            Opacity = open ? 1 : 0,
            Child = sheet,
            Margin = new Thickness(0, open ? 8 : 0, 0, 0)
        };

        bool busy = false;
        head.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (busy)
                return;
            bool next = !_seatOpen.Contains(key);
            if (next)
                _seatOpen.Add(key);
            else
                _seatOpen.Remove(key);
            busy = true;
            SeatUnfold(leaf, sheet, scale, slide, chevron, next, () => busy = false);
        };
        head.MouseEnter += (_, _) => labels.Opacity = 0.86;
        head.MouseLeave += (_, _) => labels.Opacity = 1;

        root.Children.Add(head);
        root.Children.Add(leaf);
        return root;
    }

    static void SeatUnfold(
        Border leaf,
        UIElement sheet,
        ScaleTransform scale,
        TranslateTransform slide,
        FrameworkElement chevron,
        bool open,
        Action done)
    {
        leaf.BeginAnimation(Border.HeightProperty, null);
        leaf.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        slide.BeginAnimation(TranslateTransform.YProperty, null);

        double from = leaf.ActualHeight;
        if (from < 0.5 && leaf.Height > 0.5)
            from = leaf.Height;

        double width = leaf.ActualWidth;
        if (width < 8 && leaf.Parent is FrameworkElement parent)
            width = parent.ActualWidth;
        if (width < 8)
            width = 320;

        sheet.Measure(new System.Windows.Size(width, double.PositiveInfinity));
        double target = Math.Max(1, sheet.DesiredSize.Height + 8);
        leaf.Margin = new Thickness(0, 8, 0, 0);
        leaf.Height = from;

        var ease = new CubicEase { EasingMode = open ? EasingMode.EaseOut : EasingMode.EaseIn };
        var time = TimeSpan.FromMilliseconds(open ? 340 : 240);
        var height = new DoubleAnimation(from, open ? target : 0, time) { EasingFunction = ease };
        var fade = new DoubleAnimation(leaf.Opacity, open ? 1 : 0, time) { EasingFunction = ease };
        var grow = new DoubleAnimation(scale.ScaleY, open ? 1 : 0.9, time) { EasingFunction = ease };
        var lift = new DoubleAnimation(slide.Y, open ? 0 : -12, time) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            leaf.BeginAnimation(Border.HeightProperty, null);
            leaf.Height = open ? double.NaN : 0;
            leaf.Opacity = open ? 1 : 0;
            leaf.Margin = new Thickness(0, open ? 8 : 0, 0, 0);
            scale.ScaleY = open ? 1 : 0.92;
            slide.Y = open ? 0 : -10;
            done();
        };

        if (chevron.RenderTransform is RotateTransform turn)
        {
            turn.BeginAnimation(RotateTransform.AngleProperty, null);
            turn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(open ? 90 : 0, time) { EasingFunction = ease });
        }

        leaf.BeginAnimation(Border.HeightProperty, height);
        leaf.BeginAnimation(UIElement.OpacityProperty, fade);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        slide.BeginAnimation(TranslateTransform.YProperty, lift);
    }

    static FrameworkElement SeatChevron(bool open)
    {
        var turn = new RotateTransform(open ? 90 : 0);
        return new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 0 0 L 6 5 L 0 10 Z"),
            Fill = TemplateTheme.Brush(TemplateTheme.FgDim),
            Width = 8,
            Height = 12,
            Stretch = Stretch.Fill,
            Margin = new Thickness(10, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = turn
        };
    }

    static UIElement SeatFactsSheet(string seat, bool mine)
    {
        var card = mine ? SeatRoster.Collect() : SeatRoster.Find(seat);
        var box = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgDeep),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10)
        };
        if (card == null)
        {
            box.Child = new TextBlock
            {
                Text = "Компьютер ещё не прислал имя, систему и время. Пусть он откроет новую Zwmenu.",
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
            };
            return box;
        }

        var wrap = new StackPanel();
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel();
        var right = new StackPanel();
        Grid.SetColumn(right, 2);
        left.Children.Add(SeatPair("Имя ПК", card.Name));
        left.Children.Add(SeatPair("Пользователь", card.User));
        left.Children.Add(SeatPair("Домен", card.Domain));
        left.Children.Add(SeatPair("Модель", card.Model));
        left.Children.Add(SeatPair("Процессор", card.Cpu));
        left.Children.Add(SeatPair("Память", card.Ram));
        left.Children.Add(SeatPair("Экран", card.Screen));
        right.Children.Add(SeatPair("Система", card.Os));
        right.Children.Add(SeatPair("Язык", card.Lang));
        right.Children.Add(SeatPair("Формат", card.Format));
        right.Children.Add(SeatPair("Регион", card.Region));
        right.Children.Add(SeatPair("Дата", card.Date));
        right.Children.Add(SeatPair("Время", card.Time));
        right.Children.Add(SeatPair("Пояс", card.Zone));
        right.Children.Add(SeatPair("Версия", card.Version));
        right.Children.Add(SeatPair("Связь", mine ? "этот компьютер" : SeatRoster.When(card.Seen)));
        grid.Children.Add(left);
        grid.Children.Add(right);
        wrap.Children.Add(grid);
        wrap.Children.Add(SeatPair("ID", ShownSeat(card.Seat.Length == 32 ? card.Seat : seat)));
        box.Child = wrap;
        return box;
    }

    static UIElement SeatPair(string label, string value)
    {
        var row = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim)
        });
        row.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(value) ? "нет данных" : value,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
        });
        return row;
    }

    static string SeatBrief(SeatCard card, bool mine)
    {
        var bits = new List<string>();
        if (!string.IsNullOrWhiteSpace(card.Os))
            bits.Add(ShortOs(card.Os));
        if (!string.IsNullOrWhiteSpace(card.Lang))
            bits.Add(ShortLang(card.Lang));
        if (!string.IsNullOrWhiteSpace(card.Time))
            bits.Add(card.Date.Length > 0 ? card.Date + " " + card.Time : card.Time);
        if (!mine && card.Seen > 0)
            bits.Add(SeatRoster.Ago(card.Seen));
        return bits.Count == 0 ? "Сведения есть, раскрой строку" : string.Join(", ", bits);
    }

    static string ShortOs(string os)
    {
        string text = os.Replace(" сборка ", " ", StringComparison.Ordinal);
        int cut = text.IndexOf(" X64", StringComparison.OrdinalIgnoreCase);
        if (cut < 0)
            cut = text.IndexOf(" X86", StringComparison.OrdinalIgnoreCase);
        if (cut > 0)
            text = text[..cut];
        return text.Trim();
    }

    static string ShortLang(string lang)
    {
        int cut = lang.IndexOf(" (", StringComparison.Ordinal);
        return cut > 0 ? lang[..cut] : lang;
    }

    static string ShortSeat(string seat) => seat.Length == 32
        ? seat[..4] + " " + seat[4..8] + "  " + seat[24..28] + " " + seat[28..]
        : seat;

    static Border SeatCard(UIElement child, Thickness? padding = null) =>
        TemplateTheme.Frame(child, padding ?? new Thickness(16), 16);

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
        Margin = new Thickness(0, 8, 0, 0),
        FontSize = size,
        FontFamily = new FontFamily("Consolas"),
        TextWrapping = TextWrapping.Wrap,
        Foreground = TemplateTheme.Brush(TemplateTheme.Fg)
    };

    static string ShownSeat(string seat) => seat.Length == 32
        ? seat[..4] + " " + seat[4..8] + " " + seat[8..12] + " " + seat[12..16] + " " + seat[16..20] + " " + seat[20..24] + " " + seat[24..28] + " " + seat[28..]
        : seat;
}
