using System.Windows;
using System.Windows.Controls;
using Zwmenu.Overlay;
using System.Windows.Media;
using System.Windows.Shapes;
using Zwmenu.Services;

namespace Zwmenu.Settings;

public partial class SettingsWindow
{
    private const string WorldPaceNote = "Отметка при запуске и раз в два часа. Список читается при открытии страницы.";

    private string _page = "wheel";
    private bool _worldReady;
    private TextBlock? _worldNumber;
    private TextBlock? _worldWord;
    private TextBlock? _worldDay;
    private TextBlock? _worldNote;
    private StackPanel? _worldCards;

    private static readonly SolidColorBrush WorldMint = BrushOf(0xFF, 0x6E, 0xE0, 0xC4);
    private static readonly SolidColorBrush WorldInk = BrushOf(0xFF, 0xEC, 0xEF, 0xF3);
    private static readonly SolidColorBrush WorldDim = BrushOf(0xB8, 0x8A, 0x92, 0x9C);
    private static readonly SolidColorBrush WorldCard = BrushOf(0xF0, 0x11, 0x13, 0x17);
    private static readonly SolidColorBrush WorldLine = BrushOf(0xFF, 0x2A, 0x31, 0x3A);
    private static readonly SolidColorBrush WorldSoft = BrushOf(0xFF, 0x14, 0x28, 0x26);
    private static readonly SolidColorBrush WorldMintLine = BrushOf(0x66, 0x6E, 0xE0, 0xC4);

    private void HookWorld()
    {
        PresenceService.Changed += OnPresenceEvent;
        Closed += (_, _) => PresenceService.Changed -= OnPresenceEvent;
        IsVisibleChanged += (_, _) => SyncWorld();
    }

    private void OnPresenceEvent()
    {
        if (Dispatcher.CheckAccess())
            OnPresence();
        else
            Dispatcher.BeginInvoke(OnPresence);
    }

    private void OnPresence()
    {
        if (!IsLoaded || _page != "world" || !IsVisible)
            return;
        try { PaintWorld(); }
        catch { /* страница уже закрывается */ }
    }

    private void SyncWorld()
    {
        bool on = IsVisible && _page == "world";
        if (!on)
            return;

        EnsureWorld();
        PaintWorld();
        _ = PresenceService.Refresh();
    }

    private void EnsureWorld()
    {
        if (_worldReady)
            return;
        _worldReady = true;
        TrayPaint.HideBars(PageWorld);
        WorldHost.Children.Clear();

        var pulse = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = WorldMint,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        var live = new TextBlock
        {
            Text = "ЖИВОЙ СИГНАЛ",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorldMint,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        var liveRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        liveRow.Children.Add(pulse);
        liveRow.Children.Add(live);

        _worldNumber = new TextBlock
        {
            Text = "…",
            FontSize = 58,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorldInk,
            LineHeight = 60
        };
        _worldWord = new TextBlock
        {
            Text = "считаю компьютеры",
            FontSize = 15,
            Foreground = WorldDim,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var left = new StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center };
        left.Children.Add(liveRow);
        left.Children.Add(_worldNumber);
        left.Children.Add(_worldWord);

        _worldDay = new TextBlock
        {
            Text = "…",
            FontSize = 26,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorldMint,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        var dayWord = new TextBlock
        {
            Text = "за сутки",
            FontSize = 12,
            Foreground = WorldDim,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var dayStack = new StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center };
        dayStack.Children.Add(_worldDay);
        dayStack.Children.Add(dayWord);
        var badge = new Border
        {
            Width = 108,
            Height = 108,
            CornerRadius = new CornerRadius(24),
            Background = WorldSoft,
            BorderBrush = WorldMintLine,
            BorderThickness = new Thickness(1),
            Child = dayStack,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };

        var row = new Grid { Margin = new Thickness(8, 0, 8, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(badge, 1);
        row.Children.Add(left);
        row.Children.Add(badge);

        var hero = new Border
        {
            Background = WorldCard,
            BorderBrush = WorldLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(22, 18, 18, 18),
            Child = row
        };
        WorldHost.Children.Add(hero);

        WorldHost.Children.Add(new TextBlock
        {
            Text = "Рядом или далеко: здесь каждый компьютер, где Zwmenu сейчас запущен.",
            Margin = new Thickness(4, 14, 4, 0),
            FontSize = 13,
            Foreground = WorldDim,
            TextWrapping = System.Windows.TextWrapping.Wrap
        });

        WorldHost.Children.Add(new TextBlock
        {
            Text = "Кто запущен",
            Margin = new Thickness(4, 22, 4, 10),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorldInk
        });

        _worldCards = new StackPanel();
        WorldHost.Children.Add(_worldCards);

        _worldNote = new TextBlock
        {
            Margin = new Thickness(4, 12, 4, 4),
            FontSize = 12.5,
            Foreground = WorldDim,
            TextWrapping = System.Windows.TextWrapping.Wrap,
            Text = WorldPaceNote
        };
        WorldHost.Children.Add(_worldNote);
    }

    private void PaintWorld()
    {
        if (!_worldReady || _worldNumber == null || _worldWord == null || _worldDay == null || _worldCards == null || _worldNote == null)
            return;

        var snap = PresenceService.Latest;
        if (snap == null)
        {
            _worldNumber.Text = "…";
            _worldWord.Text = PresenceService.LinkDown ? "счётчик молчит" : "считаю компьютеры";
            _worldDay.Text = "…";
            _worldCards.Children.Clear();
            _worldCards.Children.Add(QuietCard(PresenceService.LinkDown
                ? "Счётчик не ответил. Список появится, когда связь вернётся."
                : "Секунду. Отметка этого компьютера уже уходит."));
            _worldNote.Text = PresenceService.LinkDown
                ? "Связь со счётчиком сейчас не отвечает."
                : WorldPaceNote;
            return;
        }

        _worldNumber.Text = snap.Online.ToString();
        _worldWord.Text = snap.Online == 0 ? "никого в программе" : Computers(snap.Online) + " в программе";
        _worldDay.Text = snap.Day.ToString();
        _worldNote.Text = PresenceService.LinkDown
            ? "Связь прервалась. На экране последний ответ."
            : WorldPaceNote;

        var list = snap.Machines
            .Where(m => !string.IsNullOrWhiteSpace(m.Id))
            .OrderBy(m => !Here(m))
            .ThenBy(m => m.Ago)
            .ToList();
        var clashes = list
            .GroupBy(m => m.Name)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

        _worldCards.Children.Clear();
        if (list.Count == 0)
        {
            _worldCards.Children.Add(QuietCard("Пока никого. Отметка этого компьютера уходит при запуске."));
            return;
        }

        foreach (var machine in list)
            _worldCards.Children.Add(MachineCard(machine, clashes.Contains(machine.Name)));
    }

    private UIElement MachineCard(PresenceMachine machine, bool clash)
    {
        bool here = Here(machine);
        string letter = Monogram(machine.Name);
        var badge = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(23),
            Background = WorldSoft,
            BorderBrush = here ? WorldMintLine : WorldLine,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Child = new Grid
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = letter,
                        FontSize = 18,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = WorldMint,
                        HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                        VerticalAlignment = System.Windows.VerticalAlignment.Center
                    }
                }
            }
        };

        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(machine.Name) ? "Компьютер" : machine.Name,
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = WorldInk,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            TextTrimming = System.Windows.TextTrimming.CharacterEllipsis
        };
        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(title);
        if (here)
        {
            titleRow.Children.Add(new Border
            {
                Background = WorldSoft,
                BorderBrush = WorldMintLine,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "этот компьютер",
                    FontSize = 11.5,
                    Foreground = WorldMint
                }
            });
        }

        string second = string.IsNullOrWhiteSpace(machine.Version) ? "" : "версия " + machine.Version;
        if (clash && machine.Id.Length >= 4)
        {
            string tail = machine.Id[..4];
            second = second.Length == 0 ? tail : second + "  ·  " + tail;
        }

        var sub = new TextBlock
        {
            Text = second,
            FontSize = 12.5,
            Foreground = WorldDim,
            Margin = new Thickness(0, 3, 0, 0)
        };
        var text = new StackPanel { VerticalAlignment = System.Windows.VerticalAlignment.Center };
        text.Children.Add(titleRow);
        if (second.Length > 0)
            text.Children.Add(sub);

        var ago = new TextBlock
        {
            Text = Ago(machine.Ago),
            FontSize = 12.5,
            Foreground = machine.Ago < 10 ? WorldMint : WorldDim,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        Grid.SetColumn(ago, 2);
        grid.Children.Add(badge);
        grid.Children.Add(text);
        grid.Children.Add(ago);

        return new Border
        {
            Background = WorldCard,
            BorderBrush = here ? WorldMintLine : WorldLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(14, 12, 16, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid
        };
    }

    private static Border QuietCard(string text)
    {
        return new Border
        {
            Background = WorldCard,
            BorderBrush = WorldLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 14, 16, 14),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 13.5,
                Foreground = WorldDim,
                TextWrapping = System.Windows.TextWrapping.Wrap
            }
        };
    }

    private static bool Here(PresenceMachine machine)
        => string.Equals(machine.Id, PresenceService.MachineId, StringComparison.OrdinalIgnoreCase);

    private static string Monogram(string name)
    {
        foreach (char ch in name)
        {
            if (char.IsLetterOrDigit(ch))
                return char.ToUpperInvariant(ch).ToString();
        }
        return "•";
    }

    private static string Ago(int sec)
    {
        if (sec < 5)
            return "только что";
        if (sec < 60)
            return sec + " с";
        int min = sec / 60;
        if (min < 60)
            return min + " мин";
        return (sec / 3600) + " ч";
    }

    private static string Computers(int n)
    {
        int n100 = n % 100;
        int n10 = n % 10;
        if (n100 is >= 11 and <= 14)
            return "компьютеров";
        if (n10 == 1)
            return "компьютер";
        if (n10 is >= 2 and <= 4)
            return "компьютера";
        return "компьютеров";
    }

    private static SolidColorBrush BrushOf(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
