using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using Zwmenu.Services;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace Zwmenu.Overlay;

/// <summary>Будильники, календарь и вид часов в одном окне.</summary>
sealed class ClockBoardWindow : Window
{
    readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 0) };
    readonly Grid _body = new() { Margin = new Thickness(12) };
    readonly ClockSound _preview = new();
    int _tab;
    ClockAlarm? _alarm;
    ClockTask? _task;
    DateTime _month = new(DateTime.Now.Year, DateTime.Now.Month, 1);
    DateTime _picked = DateTime.Now.Date;
    bool _loading;

    public ClockBoardWindow()
    {
        Title = "Часы";
        Width = 820;
        Height = 620;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        TemplateTheme.ApplyChrome(this);

        var root = new DockPanel();
        var bar = TemplateTheme.TitleBar("Часы и будильник", Drag);
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        };
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_tabs, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_tabs);
        root.Children.Add(_body);
        Content = root;
        Closed += (_, _) =>
        {
            _preview.Dispose();
            ClockHost.SaveSoon();
        };
        ShowTab(0);
    }

    public void ShowTab(int tab)
    {
        _tab = Math.Clamp(tab, 0, 2);
        PaintTabs();
        Reload();
    }

    public void Reload()
    {
        if (_tab == 0)
            PaintAlarms();
        else if (_tab == 1)
            PaintCalendar();
        else
            PaintLook();
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try { DragMove(); } catch { /* окно уже закрыто */ }
        }
    }

    void PaintTabs()
    {
        _tabs.Children.Clear();
        _tabs.Children.Add(Tab("Будильники", 0));
        _tabs.Children.Add(Tab("Календарь", 1));
        _tabs.Children.Add(Tab("Вид", 2));
        var close = TemplateTheme.Pill("Закрыть", Close);
        close.Margin = new Thickness(12, 0, 0, 6);
        _tabs.Children.Add(close);
    }

    Border Tab(string text, int tab)
    {
        var pill = TemplateTheme.Pill(text, () => ShowTab(tab), accent: _tab == tab);
        return pill;
    }

    void PaintAlarms()
    {
        if (_alarm == null && ClockHost.Settings.Alarms.Count > 0)
            _alarm = ClockHost.Settings.Alarms[0];
        else if (_alarm != null && ClockHost.Settings.Alarms.All(a => a.Id != _alarm.Id))
            _alarm = ClockHost.Settings.Alarms.Count > 0 ? ClockHost.Settings.Alarms[0] : null;

        _body.Children.Clear();
        _body.ColumnDefinitions.Clear();
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new DockPanel();
        var add = TemplateTheme.Pill("Добавить", AddAlarm, accent: true);
        add.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(add, Dock.Top);
        left.Children.Add(add);

        var list = TemplateTheme.DarkList();
        Quiet(list);
        foreach (var alarm in ClockHost.Settings.Alarms)
            list.Items.Add(AlarmCaption(alarm));
        if (_alarm != null)
        {
            int at = ClockHost.Settings.Alarms.FindIndex(a => a.Id == _alarm.Id);
            if (at >= 0)
                list.SelectedIndex = at;
        }
        else if (list.Items.Count > 0)
            list.SelectedIndex = 0;

        list.SelectionChanged += (_, _) =>
        {
            if (_loading)
                return;
            int i = list.SelectedIndex;
            _alarm = i >= 0 && i < ClockHost.Settings.Alarms.Count ? ClockHost.Settings.Alarms[i] : null;
            PaintAlarms();
        };
        left.Children.Add(list);
        Grid.SetColumn(left, 0);
        _body.Children.Add(left);

        var editor = BuildAlarmEditor();
        Grid.SetColumn(editor, 2);
        _body.Children.Add(editor);
    }

    UIElement BuildAlarmEditor()
    {
        if (_alarm == null)
        {
            return TemplateTheme.Frame(new TextBlock
            {
                Text = "Выбери будильник или добавь новый.",
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                Margin = new Thickness(8)
            });
        }

        var alarm = _alarm;
        _loading = true;
        var stack = new StackPanel();
        var enabled = TemplateTheme.Tick("Включён");
        enabled.IsChecked = alarm.IsEnabled;
        enabled.Checked += (_, _) => { alarm.IsEnabled = true; ClockHost.NotifyData(); };
        enabled.Unchecked += (_, _) => { alarm.IsEnabled = false; ClockHost.NotifyData(); };
        stack.Children.Add(enabled);

        stack.Children.Add(Label("Название"));
        var title = TemplateTheme.Field();
        title.Text = alarm.Title;
        title.LostFocus += (_, _) => { alarm.Title = title.Text.Trim(); ClockHost.NotifyData(); };
        stack.Children.Add(title);

        stack.Children.Add(Label("Когда"));
        var modes = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        modes.Children.Add(ModePill("Один раз", ClockSchedule.Once, alarm));
        modes.Children.Add(ModePill("Каждый день", ClockSchedule.Daily, alarm));
        modes.Children.Add(ModePill("По дням", ClockSchedule.Weekdays, alarm));
        modes.Children.Add(ModePill("Каждый месяц", ClockSchedule.Monthly, alarm));
        stack.Children.Add(modes);

        if (alarm.ScheduleMode is ClockSchedule.Once or ClockSchedule.Monthly)
        {
            stack.Children.Add(Label("Дата"));
            var date = TemplateTheme.Field();
            date.Text = alarm.TriggerAt.ToString("dd.MM.yyyy");
            date.LostFocus += (_, _) =>
            {
                if (DateTime.TryParseExact(date.Text.Trim(), "dd.MM.yyyy", null, System.Globalization.DateTimeStyles.None, out var day))
                    alarm.TriggerAt = day.Date + alarm.TriggerAt.TimeOfDay;
                date.Text = alarm.TriggerAt.ToString("dd.MM.yyyy");
                ClockHost.NotifyData();
            };
            stack.Children.Add(date);
        }

        if (alarm.ScheduleMode == ClockSchedule.Weekdays)
        {
            var days = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            days.Children.Add(DayTick("Пн", alarm.Monday, v => alarm.Monday = v));
            days.Children.Add(DayTick("Вт", alarm.Tuesday, v => alarm.Tuesday = v));
            days.Children.Add(DayTick("Ср", alarm.Wednesday, v => alarm.Wednesday = v));
            days.Children.Add(DayTick("Чт", alarm.Thursday, v => alarm.Thursday = v));
            days.Children.Add(DayTick("Пт", alarm.Friday, v => alarm.Friday = v));
            days.Children.Add(DayTick("Сб", alarm.Saturday, v => alarm.Saturday = v));
            days.Children.Add(DayTick("Вс", alarm.Sunday, v => alarm.Sunday = v));
            stack.Children.Add(days);
        }

        stack.Children.Add(Label("Время"));
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var hour = TemplateTheme.Field();
        hour.Width = 56;
        hour.Text = alarm.TriggerAt.Hour.ToString("00");
        var minute = TemplateTheme.Field();
        minute.Width = 56;
        minute.Margin = new Thickness(8, 0, 0, 0);
        minute.Text = alarm.TriggerAt.Minute.ToString("00");
        void ReadTime()
        {
            int h = Parse(hour.Text, alarm.TriggerAt.Hour, 0, 23);
            int m = Parse(minute.Text, alarm.TriggerAt.Minute, 0, 59);
            alarm.TriggerAt = alarm.TriggerAt.Date + new TimeSpan(h, m, 0);
            hour.Text = h.ToString("00");
            minute.Text = m.ToString("00");
            ClockHost.NotifyData();
        }
        hour.LostFocus += (_, _) => ReadTime();
        minute.LostFocus += (_, _) => ReadTime();
        timeRow.Children.Add(hour);
        timeRow.Children.Add(new TextBlock
        {
            Text = ":",
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        });
        timeRow.Children.Add(minute);
        stack.Children.Add(timeRow);

        stack.Children.Add(Label("Громкость"));
        stack.Children.Add(UnitRow(alarm.VolumePercent, 0, 100, "процент", v => alarm.VolumePercent = v));
        stack.Children.Add(Label("Повтор звука"));
        stack.Children.Add(UnitRow(alarm.RepeatMinutes, 1, 60, "мин, если не выключили", v => alarm.RepeatMinutes = v));
        stack.Children.Add(Label("Отложить"));
        stack.Children.Add(UnitRow(alarm.SnoozeMinutes, 1, 120, "мин", v => alarm.SnoozeMinutes = v));

        stack.Children.Add(Label("Звук"));
        var track = TemplateTheme.Field();
        track.Text = string.IsNullOrWhiteSpace(alarm.TrackPath) ? "Звук Windows" : alarm.TrackPath;
        track.IsReadOnly = true;
        stack.Children.Add(track);
        var soundRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 8) };
        soundRow.Children.Add(TemplateTheme.Pill("Выбрать", () =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Звук|*.wav;*.mp3;*.wma;*.m4a|Все файлы|*.*" };
            if (dlg.ShowDialog(this) != true)
                return;
            alarm.TrackPath = dlg.FileName;
            ClockHost.NotifyData();
            PaintAlarms();
        }));
        soundRow.Children.Add(TemplateTheme.Pill("Слушать", () => _preview.Play(alarm.TrackPath, alarm.VolumePercent, loop: false)));
        soundRow.Children.Add(TemplateTheme.Pill("Стоп", () => _preview.Stop()));
        stack.Children.Add(soundRow);

        var motivation = TemplateTheme.Tick("Мотивация: фразы и телеграм");
        motivation.IsChecked = alarm.MotivationEnabled;
        motivation.Checked += (_, _) => { alarm.MotivationEnabled = true; ClockHost.NotifyData(); PaintAlarms(); };
        motivation.Unchecked += (_, _) => { alarm.MotivationEnabled = false; ClockHost.NotifyData(); PaintAlarms(); };
        stack.Children.Add(motivation);

        if (alarm.MotivationEnabled)
        {
            stack.Children.Add(Label("Ждать до голоса"));
            stack.Children.Add(UnitRow(alarm.MotivationWarnAfterSeconds, 1, 120, "сек", v => alarm.MotivationWarnAfterSeconds = v));
            stack.Children.Add(Label("Ждать до телеграма"));
            stack.Children.Add(UnitRow(alarm.MotivationSendAfterSeconds, 1, 120, "сек после голоса", v => alarm.MotivationSendAfterSeconds = v));

            stack.Children.Add(Label("Кому писать"));
            var targets = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            targets.Children.Add(TargetPill("Избранное", ClockTelegramTarget.SavedMessages, alarm));
            targets.Children.Add(TargetPill("Один чат", ClockTelegramTarget.SpecificChat, alarm));
            targets.Children.Add(TargetPill("Случайный из списка", ClockTelegramTarget.RandomFromList, alarm));
            stack.Children.Add(targets);

            if (alarm.TelegramTarget == ClockTelegramTarget.SpecificChat)
            {
                stack.Children.Add(Label("Имя чата"));
                var chat = TemplateTheme.Field();
                chat.Text = alarm.TelegramChatName;
                chat.LostFocus += (_, _) => { alarm.TelegramChatName = chat.Text.Trim(); ClockHost.NotifyData(); };
                stack.Children.Add(chat);
            }

            if (alarm.TelegramTarget == ClockTelegramTarget.RandomFromList)
            {
                stack.Children.Add(Label("Список чатов, каждый с новой строки"));
                var list = TemplateTheme.Field(true);
                list.MinHeight = 64;
                list.Text = alarm.TelegramChatListText;
                list.LostFocus += (_, _) => { alarm.TelegramChatListText = list.Text; ClockHost.NotifyData(); };
                stack.Children.Add(list);
            }

            stack.Children.Add(Label("Сообщение в телеграм"));
            var msg = TemplateTheme.Field(true);
            msg.MinHeight = 64;
            msg.Text = alarm.MotivationMessage;
            msg.LostFocus += (_, _) => { alarm.MotivationMessage = msg.Text; ClockHost.NotifyData(); };
            stack.Children.Add(msg);
            stack.Children.Add(new TextBlock
            {
                Text = "Несколько вариантов: каждый с новой строки. Между вариантами отдельная строка из трёх знаков минус.",
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8)
            });
            var sendStatus = new TextBlock
            {
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 8)
            };
            var sendRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            sendRow.Children.Add(TemplateTheme.Pill("Проверить отправку", () =>
            {
                var chatName = alarm.ResolveTelegramChat();
                var text = alarm.ResolveTelegramMessage();
                var ask = System.Windows.MessageBox.Show(
                    "Сейчас уйдёт настоящее сообщение в чат: " + chatName + ". Продолжить?",
                    "Часы",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (ask != MessageBoxResult.Yes)
                    return;
                sendStatus.Text = "Открываю телеграм и пишу в " + chatName;
                Task.Run(() =>
                {
                    bool ok = false;
                    try { ok = ClockTelegram.TrySend(chatName, text); }
                    catch { ok = false; }
                    Dispatcher.BeginInvoke(() =>
                    {
                        sendStatus.Text = ok
                            ? "Телеграм был впереди. Проверь чат: " + chatName
                            : "Не вышло открыть телеграм. Если он в трее, окно всё равно должно найтись. Проверь, что клиент установлен.";
                    });
                });
            }, accent: true));
            stack.Children.Add(sendRow);
            stack.Children.Add(sendStatus);
            stack.Children.Add(new TextBlock
            {
                Text = "Имя чата пиши как в поиске телеграма. Если выключить будильник до таймера, ничего не уйдёт. Окно телеграма находится даже когда клиент спрятан в трее.",
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var clips = ClockVoices.Load();
            if (clips.Count > 0)
            {
                stack.Children.Add(Label("Фразы"));
                foreach (var clip in clips)
                {
                    var tick = TemplateTheme.Tick(string.IsNullOrWhiteSpace(clip.Title) ? "Фраза" : clip.Title);
                    tick.IsChecked = alarm.MotivationVoiceIds.Contains(clip.Id);
                    var id = clip.Id;
                    tick.Checked += (_, _) =>
                    {
                        if (!alarm.MotivationVoiceIds.Contains(id))
                            alarm.MotivationVoiceIds.Add(id);
                        ClockHost.NotifyData();
                    };
                    tick.Unchecked += (_, _) =>
                    {
                        alarm.MotivationVoiceIds.Remove(id);
                        ClockHost.NotifyData();
                    };
                    stack.Children.Add(tick);
                }
            }
        }

        var remove = TemplateTheme.Pill("Удалить", () =>
        {
            ClockHost.Settings.Alarms.Remove(alarm);
            _alarm = null;
            ClockHost.NotifyData();
            Reload();
        }, danger: true);
        remove.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(remove);

        _loading = false;
        return TrayPaint.HiddenScroll(stack);
    }

    void PaintCalendar()
    {
        _body.Children.Clear();
        _body.ColumnDefinitions.Clear();
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });

        var left = new DockPanel();
        var nav = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var prev = TemplateTheme.Pill("Назад", () => { _month = _month.AddMonths(-1); PaintCalendar(); });
        var next = TemplateTheme.Pill("Дальше", () => { _month = _month.AddMonths(1); PaintCalendar(); });
        DockPanel.SetDock(next, Dock.Right);
        nav.Children.Add(next);
        nav.Children.Add(prev);
        nav.Children.Add(new TextBlock
        {
            Text = MonthName(_month.Month) + " " + _month.Year,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        });
        DockPanel.SetDock(nav, Dock.Top);
        left.Children.Add(nav);

        var grid = new Grid();
        for (int i = 0; i < 7; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < 7; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = i == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        string[] names = ["Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс"];
        for (int i = 0; i < 7; i++)
        {
            var head = new TextBlock
            {
                Text = names[i],
                Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6)
            };
            Grid.SetColumn(head, i);
            grid.Children.Add(head);
        }

        int shift = ((int)_month.DayOfWeek + 6) % 7;
        int days = DateTime.DaysInMonth(_month.Year, _month.Month);
        for (int day = 1; day <= days; day++)
        {
            int slot = shift + day - 1;
            var date = new DateTime(_month.Year, _month.Month, day);
            bool has = ClockHost.Settings.CalendarTasks.Any(t => t.IsEnabled && t.MatchesDate(date));
            bool today = date == DateTime.Now.Date;
            bool picked = date == _picked;
            var cell = new Border
            {
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = TemplateTheme.Brush(picked ? TemplateTheme.ListSel : TemplateTheme.BtnBg),
                BorderBrush = TemplateTheme.Brush(today ? TemplateTheme.AccentText : TemplateTheme.Border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                Child = new TextBlock
                {
                    Text = day.ToString(),
                    Foreground = TemplateTheme.Brush(has ? TemplateTheme.AccentText : TemplateTheme.Fg),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontWeight = has ? FontWeights.SemiBold : FontWeights.Normal
                }
            };
            var chosen = date;
            cell.MouseLeftButtonUp += (_, _) =>
            {
                _picked = chosen;
                PaintCalendar();
            };
            Grid.SetColumn(cell, slot % 7);
            Grid.SetRow(cell, slot / 7 + 1);
            grid.Children.Add(cell);
        }

        left.Children.Add(grid);
        Grid.SetColumn(left, 0);
        _body.Children.Add(left);

        var right = BuildTaskPane();
        Grid.SetColumn(right, 2);
        _body.Children.Add(right);
    }

    UIElement BuildTaskPane()
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = _picked.ToString("dd.MM.yyyy"),
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        stack.Children.Add(TemplateTheme.Pill("Новая задача", AddTask, accent: true));

        var dayTasks = ClockHost.Settings.CalendarTasks.Where(t => t.MatchesDate(_picked)).ToList();
        foreach (var task in dayTasks)
        {
            var row = TemplateTheme.Pill(
                (task.IsEnabled ? task.DueAt.ToString("HH:mm") : "выкл") + "  " + task.Title,
                () => { _task = task; PaintCalendar(); },
                accent: _task?.Id == task.Id);
            row.Margin = new Thickness(0, 6, 0, 0);
            stack.Children.Add(row);
        }

        if (_task != null && _task.MatchesDate(_picked))
            FillTaskEditor(stack, _task);

        return TrayPaint.HiddenScroll(stack);
    }

    void FillTaskEditor(StackPanel stack, ClockTask task)
    {
        stack.Children.Add(Label("Название"));
        var title = TemplateTheme.Field();
        title.Text = task.Title;
        title.LostFocus += (_, _) => { task.Title = title.Text.Trim(); ClockHost.NotifyData(); };
        stack.Children.Add(title);

        stack.Children.Add(Label("Заметка"));
        var note = TemplateTheme.Field(true);
        note.MinHeight = 56;
        note.Text = task.Note;
        note.LostFocus += (_, _) => { task.Note = note.Text; ClockHost.NotifyData(); };
        stack.Children.Add(note);

        stack.Children.Add(Label("Время"));
        var timeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var hour = TemplateTheme.Field();
        hour.Width = 56;
        hour.Text = task.DueAt.Hour.ToString("00");
        var minute = TemplateTheme.Field();
        minute.Width = 56;
        minute.Margin = new Thickness(8, 0, 0, 0);
        minute.Text = task.DueAt.Minute.ToString("00");
        void ReadTime()
        {
            int h = Parse(hour.Text, task.DueAt.Hour, 0, 23);
            int m = Parse(minute.Text, task.DueAt.Minute, 0, 59);
            task.DueAt = task.DueAt.Date + new TimeSpan(h, m, 0);
            ClockHost.NotifyData();
        }
        hour.LostFocus += (_, _) => ReadTime();
        minute.LostFocus += (_, _) => ReadTime();
        timeRow.Children.Add(hour);
        timeRow.Children.Add(minute);
        stack.Children.Add(timeRow);

        var enabled = TemplateTheme.Tick("Включена");
        enabled.IsChecked = task.IsEnabled;
        enabled.Checked += (_, _) => { task.IsEnabled = true; ClockHost.NotifyData(); };
        enabled.Unchecked += (_, _) => { task.IsEnabled = false; ClockHost.NotifyData(); };
        stack.Children.Add(enabled);

        var yearly = TemplateTheme.Tick("Каждый год");
        yearly.IsChecked = task.RepeatYearly;
        yearly.Checked += (_, _) => { task.RepeatYearly = true; ClockHost.NotifyData(); };
        yearly.Unchecked += (_, _) => { task.RepeatYearly = false; ClockHost.NotifyData(); };
        stack.Children.Add(yearly);

        var remove = TemplateTheme.Pill("Удалить задачу", () =>
        {
            ClockHost.Settings.CalendarTasks.Remove(task);
            _task = null;
            ClockHost.NotifyData();
            Reload();
        }, danger: true);
        remove.Margin = new Thickness(0, 10, 0, 0);
        stack.Children.Add(remove);
    }

    void PaintLook()
    {
        _body.Children.Clear();
        _body.ColumnDefinitions.Clear();
        _body.RowDefinitions.Clear();
        var settings = ClockHost.Settings;
        var stack = new StackPanel();

        var visible = TemplateTheme.Tick("Показывать часы на экране");
        visible.IsChecked = settings.OverlayVisible;
        visible.Checked += (_, _) => ClockHost.SetOverlayVisible(true);
        visible.Unchecked += (_, _) => ClockHost.SetOverlayVisible(false);
        stack.Children.Add(visible);

        var seconds = TemplateTheme.Tick("Показывать секунды");
        seconds.IsChecked = settings.ShowSeconds;
        seconds.Checked += (_, _) => { settings.ShowSeconds = true; ClockHost.ApplyLook(); };
        seconds.Unchecked += (_, _) => { settings.ShowSeconds = false; ClockHost.ApplyLook(); };
        stack.Children.Add(seconds);

        var game = TemplateTheme.Tick("Прятать часы в игре");
        game.IsChecked = settings.HideInGame;
        game.Checked += (_, _) => { settings.HideInGame = true; ClockHost.ApplyLook(); };
        game.Unchecked += (_, _) => { settings.HideInGame = false; ClockHost.ApplyLook(); };
        stack.Children.Add(game);

        var hotkey = TemplateTheme.Tick("Клавиша 7 на цифровой клавиатуре прячет и возвращает часы");
        hotkey.IsChecked = settings.HotkeyToggle;
        hotkey.Checked += (_, _) => { settings.HotkeyToggle = true; ClockHost.SaveSoon(); };
        hotkey.Unchecked += (_, _) => { settings.HotkeyToggle = false; ClockHost.SaveSoon(); };
        stack.Children.Add(hotkey);

        stack.Children.Add(Label("Вид часов"));
        var looks = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        for (int i = 0; i < ClockLooks.Names.Length; i++)
        {
            int style = i;
            looks.Children.Add(TemplateTheme.Pill(ClockLooks.Names[style], () =>
            {
                settings.LookStyle = style;
                ClockHost.ApplyLook();
                ClockHost.SaveSoon();
                PaintLook();
            }, accent: settings.LookStyle == style));
        }
        stack.Children.Add(looks);

        stack.Children.Add(SliderLine(
            "Прозрачность фона",
            0,
            90,
            settings.TransparencyPercent,
            "плотнее",
            "прозрачнее",
            value =>
            {
                settings.TransparencyPercent = value;
                ClockHost.ApplyLook();
                ClockHost.SaveSoon();
            }));

        stack.Children.Add(SliderLine(
            "Размер окна",
            30,
            200,
            settings.ScalePercent,
            "меньше",
            "больше",
            value =>
            {
                settings.ScalePercent = value;
                ClockHost.ApplyLook();
                ClockHost.SaveSoon();
            }));

        stack.Children.Add(new TextBlock
        {
            Text = "Старые будильники и положение подхватываются сами, если раньше стояли отдельные часы.",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        });

        _body.Children.Add(TrayPaint.HiddenScroll(stack));
    }

    void AddAlarm()
    {
        var alarm = new ClockAlarm
        {
            Title = "Будильник",
            TriggerAt = DateTime.Now.AddMinutes(30),
            ScheduleMode = ClockSchedule.Once,
            IsEnabled = true
        };
        ClockHost.Settings.Alarms.Add(alarm);
        _alarm = alarm;
        ClockHost.NotifyData();
        Reload();
    }

    void AddTask()
    {
        var task = new ClockTask
        {
            Title = "Задача",
            DueAt = _picked.Date + DateTime.Now.TimeOfDay.Add(TimeSpan.FromHours(1)),
            IsEnabled = true
        };
        if (task.DueAt.Date != _picked.Date)
            task.DueAt = _picked.Date.AddHours(12);
        ClockHost.Settings.CalendarTasks.Add(task);
        _task = task;
        ClockHost.NotifyData();
        Reload();
    }

    Border TargetPill(string text, ClockTelegramTarget target, ClockAlarm alarm)
    {
        return TemplateTheme.Pill(text, () =>
        {
            alarm.TelegramTarget = target;
            ClockHost.NotifyData();
            PaintAlarms();
        }, accent: alarm.TelegramTarget == target);
    }

    Border ModePill(string text, ClockSchedule mode, ClockAlarm alarm)
    {
        return TemplateTheme.Pill(text, () =>
        {
            alarm.ScheduleMode = mode;
            ClockHost.NotifyData();
            PaintAlarms();
        }, accent: alarm.ScheduleMode == mode);
    }

    CheckBox DayTick(string text, bool on, Action<bool> set)
    {
        var tick = TemplateTheme.Tick(text);
        tick.IsChecked = on;
        tick.Margin = new Thickness(0, 0, 10, 4);
        tick.Checked += (_, _) => { set(true); ClockHost.NotifyData(); };
        tick.Unchecked += (_, _) => { set(false); ClockHost.NotifyData(); };
        return tick;
    }

    TextBox NumField(int value, int min, int max, Action<int> set)
    {
        var box = TemplateTheme.Field();
        box.Width = 64;
        box.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        box.Margin = new Thickness(0, 0, 8, 0);
        box.Text = value.ToString();
        box.LostFocus += (_, _) =>
        {
            int n = Parse(box.Text, value, min, max);
            box.Text = n.ToString();
            set(n);
            ClockHost.NotifyData();
        };
        return box;
    }

    StackPanel UnitRow(int value, int min, int max, string unit, Action<int> set)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(NumField(value, min, max, set));
        row.Children.Add(new TextBlock
        {
            Text = unit,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    static Slider DarkSlider(int min, int max, int value)
    {
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            IsMoveToPointEnabled = true,
            MinHeight = 28,
            Height = 28,
            Margin = new Thickness(0, 0, 0, 2),
            FocusVisualStyle = null
        };
        var fill = TemplateTheme.AccentText;
        var back = TemplateTheme.BtnBg;
        var edge = TemplateTheme.Border;
        string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
        slider.Template = (ControlTemplate)XamlReader.Parse(
            "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
            "<Grid>" +
            "<Border Height='4' CornerRadius='2' Background='" + Hex(back) + "' VerticalAlignment='Center'/>" +
            "<Track x:Name='PART_Track'>" +
            "<Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Focusable='False'><RepeatButton.Template>" +
            "<ControlTemplate TargetType='RepeatButton'><Border Height='4' CornerRadius='2' Background='" + Hex(fill) + "' VerticalAlignment='Center'/></ControlTemplate>" +
            "</RepeatButton.Template></RepeatButton></Track.DecreaseRepeatButton>" +
            "<Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Focusable='False'><RepeatButton.Template>" +
            "<ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate>" +
            "</RepeatButton.Template></RepeatButton></Track.IncreaseRepeatButton>" +
            "<Track.Thumb><Thumb Width='16' Height='16' Focusable='False'><Thumb.Template>" +
            "<ControlTemplate TargetType='Thumb'><Ellipse Fill='" + Hex(fill) + "' Stroke='" + Hex(edge) + "' StrokeThickness='2'/></ControlTemplate>" +
            "</Thumb.Template></Thumb></Track.Thumb>" +
            "</Track></Grid></ControlTemplate>");
        return slider;
    }

    UIElement SliderLine(string title, int min, int max, int value, string leftHint, string rightHint, Action<int> set)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 4) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var amount = new TextBlock
        {
            Text = value + "%",
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(amount, Dock.Right);
        head.Children.Add(amount);
        head.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        box.Children.Add(head);

        var slider = DarkSlider(min, max, value);
        slider.ValueChanged += (_, _) =>
        {
            int n = (int)Math.Round(slider.Value);
            amount.Text = n + "%";
            set(n);
        };
        box.Children.Add(slider);

        var hints = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        hints.Children.Add(new TextBlock
        {
            Text = leftHint,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 11
        });
        var right = new TextBlock
        {
            Text = rightHint,
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 11,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };
        DockPanel.SetDock(right, Dock.Right);
        hints.Children.Add(right);
        box.Children.Add(hints);
        return box;
    }

    static TextBlock Label(string text) => new()
    {
        Text = text,
        Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
        Margin = new Thickness(0, 8, 0, 4),
        FontSize = 12
    };

    static string AlarmCaption(ClockAlarm alarm)
    {
        var mark = alarm.IsEnabled ? alarm.TriggerAt.ToString("HH:mm") : "выкл";
        return mark + "  " + alarm.Title;
    }

    static int Parse(string text, int fallback, int min, int max)
    {
        if (!int.TryParse(text.Trim(), out int n))
            n = fallback;
        return Math.Clamp(n, min, max);
    }

    static string MonthName(int month) => month switch
    {
        1 => "Январь",
        2 => "Февраль",
        3 => "Март",
        4 => "Апрель",
        5 => "Май",
        6 => "Июнь",
        7 => "Июль",
        8 => "Август",
        9 => "Сентябрь",
        10 => "Октябрь",
        11 => "Ноябрь",
        _ => "Декабрь"
    };

    static void Quiet(ListBox list)
    {
        list.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        list.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        list.Loaded += (_, _) => CollapseBars(list);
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
}
