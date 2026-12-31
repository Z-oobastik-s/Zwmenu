using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Мини календарь у даты. Выезжает при наведении, задачи дня видны сразу.</summary>
sealed class ClockCalendarFlyout : Window
{
    static readonly string[] WeekNames = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс"];
    static readonly string[] MonthNames =
    [
        "Январь", "Февраль", "Март", "Апрель", "Май", "Июнь",
        "Июль", "Август", "Сентябрь", "Октябрь", "Ноябрь", "Декабрь"
    ];

    readonly TextBlock _monthLabel = new();
    readonly TextBlock _dayLabel = new();
    readonly Grid _days = new();
    readonly StackPanel _tasks = new();
    DateTime _month = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    DateTime _picked = DateTime.Now.Date;
    bool _hold;

    public ClockCalendarFlyout()
    {
        Title = "Календарь";
        Width = 332;
        SizeToContent = SizeToContent.Height;
        Height = 460;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Focusable = true;

        var root = new Border
        {
            Background = TemplateTheme.Brush(TemplateTheme.BgPanel),
            BorderBrush = TemplateTheme.Brush(TemplateTheme.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            Child = BuildBody()
        };
        Content = root;
        Loaded += (_, _) =>
        {
            TrayPaint.HideBars(this);
            CollapseBars(this);
        };
        MouseEnter += (_, _) => MouseInside?.Invoke();
        MouseLeave += (_, _) =>
        {
            if (!_hold)
                MouseOutside?.Invoke();
        };
        Rebuild();
    }

    static void CollapseBars(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.Primitives.ScrollBar bar)
            {
                bar.Visibility = Visibility.Collapsed;
                bar.Width = 0;
                bar.Height = 0;
            }
            else
                CollapseBars(child);
        }
    }

    public event Action? MouseInside;
    public event Action? MouseOutside;
    public event Action? ClosedByUser;
    public bool HoldOpen => _hold;

    public void PlaceAgainst(Window clock)
    {
        UpdateLayout();
        double width = ActualWidth > 1 ? ActualWidth : Width;
        double height = ActualHeight > 1 ? ActualHeight : Height;
        double clockWidth = clock.ActualWidth > 1 ? clock.ActualWidth : clock.Width;
        double clockHeight = clock.ActualHeight > 1 ? clock.ActualHeight : clock.Height;
        var work = SystemParameters.WorkArea;
        Left = clock.Left + clockWidth - width;
        if (Left < work.Left)
            Left = work.Left;
        if (Left + width > work.Right)
            Left = work.Right - width;

        bool preferUp = clock.Top - work.Top > height + 12;
        Top = preferUp ? clock.Top - height + 8 : clock.Top + clockHeight - 8;
        if (Top < work.Top)
            Top = work.Top;
        if (Top + height > work.Bottom)
            Top = work.Bottom - height;
    }

    public void Rebuild()
    {
        _monthLabel.Text = MonthNames[_month.Month - 1] + " " + _month.Year;
        _dayLabel.Text = _picked.ToString("dd.MM.yyyy");
        BuildDays();
        BuildTasks();
        Dispatcher.BeginInvoke(() => CollapseBars(this));
    }

    UIElement BuildBody()
    {
        var dock = new DockPanel();
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var hide = TemplateTheme.Pill("Скрыть", () =>
        {
            _hold = false;
            ClosedByUser?.Invoke();
            Hide();
        });
        hide.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(hide, Dock.Right);
        head.Children.Add(hide);
        head.Children.Add(new TextBlock
        {
            Text = "Календарь",
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var nav = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var prev = TemplateTheme.Pill("Назад", () =>
        {
            _month = _month.AddMonths(-1);
            Rebuild();
        });
        var next = TemplateTheme.Pill("Дальше", () =>
        {
            _month = _month.AddMonths(1);
            Rebuild();
        });
        DockPanel.SetDock(next, Dock.Right);
        nav.Children.Add(next);
        nav.Children.Add(prev);
        _monthLabel.Foreground = TemplateTheme.Brush(TemplateTheme.Fg);
        _monthLabel.FontWeight = FontWeights.SemiBold;
        _monthLabel.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _monthLabel.VerticalAlignment = VerticalAlignment.Center;
        nav.Children.Add(_monthLabel);
        DockPanel.SetDock(nav, Dock.Top);
        dock.Children.Add(nav);

        var week = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        for (int i = 0; i < 7; i++)
            week.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 7; i++)
        {
            var name = new TextBlock
            {
                Text = WeekNames[i],
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                FontSize = 11
            };
            Grid.SetColumn(name, i);
            week.Children.Add(name);
        }
        DockPanel.SetDock(week, Dock.Top);
        dock.Children.Add(week);

        for (int i = 0; i < 7; i++)
            _days.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 6; i++)
            _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        DockPanel.SetDock(_days, Dock.Top);
        dock.Children.Add(_days);

        var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 6) };
        var add = TemplateTheme.Pill("Задача", AddTask, accent: true);
        DockPanel.SetDock(add, Dock.Right);
        foot.Children.Add(add);
        _dayLabel.Foreground = TemplateTheme.Brush(TemplateTheme.FgDim);
        _dayLabel.VerticalAlignment = VerticalAlignment.Center;
        foot.Children.Add(_dayLabel);
        DockPanel.SetDock(foot, Dock.Top);
        dock.Children.Add(foot);

        dock.Children.Add(_tasks);
        return dock;
    }

    void BuildDays()
    {
        _days.Children.Clear();
        var first = _month;
        int pad = ((int)first.DayOfWeek + 6) % 7;
        var cursor = first.AddDays(-pad);
        for (int i = 0; i < 42; i++)
        {
            var date = cursor.AddDays(i);
            bool outside = date.Month != _month.Month;
            bool today = date == DateTime.Now.Date;
            bool picked = date == _picked;
            bool has = ClockHost.Settings.CalendarTasks.Any(t => t.IsEnabled && t.MatchesDate(date));
            var cell = new Border
            {
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Background = TemplateTheme.Brush(picked ? TemplateTheme.ListSel : TemplateTheme.BtnBg),
                BorderBrush = TemplateTheme.Brush(today ? TemplateTheme.AccentText : TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Opacity = outside ? 0.45 : 1,
                Child = new TextBlock
                {
                    Text = date.Day.ToString(),
                    Foreground = TemplateTheme.Brush(has ? TemplateTheme.AccentText : TemplateTheme.Fg),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = has || today ? FontWeights.SemiBold : FontWeights.Normal
                }
            };
            var chosen = date;
            cell.MouseLeftButtonUp += (_, _) =>
            {
                _picked = chosen.Date;
                if (chosen.Month != _month.Month || chosen.Year != _month.Year)
                    _month = new DateTime(chosen.Year, chosen.Month, 1);
                Rebuild();
            };
            Grid.SetColumn(cell, i % 7);
            Grid.SetRow(cell, i / 7);
            _days.Children.Add(cell);
        }
    }

    void BuildTasks()
    {
        _tasks.Children.Clear();
        var list = ClockHost.Settings.CalendarTasks
            .Where(t => t.MatchesDate(_picked))
            .OrderBy(t => t.DueAt.TimeOfDay)
            .ToList();
        if (list.Count == 0)
        {
            _tasks.Children.Add(new TextBlock
            {
                Text = "На этот день задач нет.",
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                Margin = new Thickness(2, 4, 2, 0)
            });
            return;
        }

        foreach (var task in list)
        {
            var row = TemplateTheme.Pill(
                (task.IsEnabled ? task.DueAt.ToString("HH:mm") : "выкл") + "  " + task.Title,
                () => EditTask(task));
            row.Margin = new Thickness(0, 0, 0, 4);
            _tasks.Children.Add(row);
        }
    }

    void AddTask()
    {
        var task = new ClockTask
        {
            Title = "Задача",
            DueAt = _picked.Date.AddHours(12),
            IsEnabled = true
        };
        ClockHost.Settings.CalendarTasks.Add(task);
        ClockHost.NotifyData();
        Rebuild();
        EditTask(task);
    }

    void EditTask(ClockTask task)
    {
        _hold = true;
        var win = new Window
        {
            Title = "Задача",
            Width = 360,
            Height = 340,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            Topmost = true
        };
        TemplateTheme.ApplyChrome(win);
        var stack = new StackPanel { Margin = new Thickness(14) };
        stack.Children.Add(new TextBlock
        {
            Text = "Название",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var title = TemplateTheme.Field();
        title.Text = task.Title;
        stack.Children.Add(title);
        stack.Children.Add(new TextBlock
        {
            Text = "Время",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            Margin = new Thickness(0, 8, 0, 4)
        });
        var time = TemplateTheme.Field();
        time.Text = task.DueAt.ToString("HH:mm");
        stack.Children.Add(time);
        stack.Children.Add(new TextBlock
        {
            Text = "Заметка",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            Margin = new Thickness(0, 8, 0, 4)
        });
        var note = TemplateTheme.Field(true);
        note.MinHeight = 64;
        note.Text = task.Note;
        stack.Children.Add(note);
        var yearly = TemplateTheme.Tick("Каждый год");
        yearly.IsChecked = task.RepeatYearly;
        yearly.Margin = new Thickness(0, 8, 0, 8);
        stack.Children.Add(yearly);
        var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        buttons.Children.Add(TemplateTheme.Pill("Сохранить", () =>
        {
            task.Title = string.IsNullOrWhiteSpace(title.Text) ? "Задача" : title.Text.Trim();
            task.Note = note.Text ?? "";
            task.RepeatYearly = yearly.IsChecked == true;
            if (TimeSpan.TryParse(time.Text.Trim(), out var tod))
                task.DueAt = task.DueAt.Date + tod;
            ClockHost.NotifyData();
            win.Close();
        }, accent: true));
        buttons.Children.Add(TemplateTheme.Pill("Удалить", () =>
        {
            ClockHost.Settings.CalendarTasks.Remove(task);
            ClockHost.NotifyData();
            win.Close();
        }, danger: true));
        stack.Children.Add(buttons);
        win.Content = TemplateTheme.Frame(stack);
        win.Closed += (_, _) =>
        {
            _hold = false;
            Rebuild();
            if (!IsMouseOver)
                MouseOutside?.Invoke();
        };
        win.Show();
        win.Activate();
    }
}
