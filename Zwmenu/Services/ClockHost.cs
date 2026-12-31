using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Zwmenu.Overlay;

namespace Zwmenu.Services;

/// <summary>
/// Часы и будильник внутри Zwmenu. Таймер спит до ближайшей минуты или звонка,
/// а не крутится каждую секунду без нужды.
/// </summary>
static class ClockHost
{
    static readonly Dictionary<string, ClockAlarm> LiveTasks = [];
    static DispatcherTimer? _wake;
    static DispatcherTimer? _save;
    static ClockOverlayWindow? _overlay;
    static ClockBoardWindow? _board;
    static ClockRingWindow? _ring;
    static string? _activeId;
    static bool _started;
    static bool _numHeld;
    static DateTime _lastToggle = DateTime.MinValue;
    static bool _gameHidden;

    public static ClockSettings Settings => ClockStore.Current;

    public static event Action? Changed;

    public static void Start()
    {
        if (_started)
            return;
        _started = true;
        ClockStore.Normalize(Settings);
        _wake = new DispatcherTimer(DispatcherPriority.Background);
        _wake.Tick += (_, _) => Pulse();
        _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _save.Tick += (_, _) =>
        {
            _save.Stop();
            try { ClockStore.Save(Settings); } catch { /* диск занят */ }
        };
        try
        {
            SystemEvents.TimeChanged += OnTimeChanged;
            SystemEvents.PowerModeChanged += OnPower;
        }
        catch
        {
            // События системы необязательны: таймер всё равно пересчитает срок.
        }

        ApplyOverlay();
        Arm();
        Pulse();
    }

    public static void Stop()
    {
        if (!_started)
            return;
        _started = false;
        _wake?.Stop();
        _save?.Stop();
        try
        {
            SystemEvents.TimeChanged -= OnTimeChanged;
            SystemEvents.PowerModeChanged -= OnPower;
        }
        catch
        {
            // уже выгружаемся
        }

        try { _ring?.ForceClose(); } catch { /* окно уже закрыто */ }
        _ring = null;
        try { _board?.Close(); } catch { /* окно уже закрыто */ }
        _board = null;
        try { _overlay?.Close(); } catch { /* окно уже закрыто */ }
        _overlay = null;
        try { ClockStore.Save(Settings); } catch { /* диск занят */ }
    }

    public static void ToggleOverlay()
    {
        Start();
        Settings.OverlayVisible = !Settings.OverlayVisible;
        SaveSoon();
        ApplyOverlay();
        Changed?.Invoke();
        Arm();
    }

    public static void SetOverlayVisible(bool visible)
    {
        Start();
        if (Settings.OverlayVisible == visible)
        {
            ApplyOverlay();
            return;
        }

        Settings.OverlayVisible = visible;
        SaveSoon();
        ApplyOverlay();
        Changed?.Invoke();
        Arm();
    }

    public static void OpenBoard(int tab = 0)
    {
        Start();
        if (_board is { IsVisible: true })
        {
            _board.ShowTab(tab);
            _board.Activate();
            return;
        }

        _board = new ClockBoardWindow();
        _board.Closed += (_, _) => _board = null;
        _board.Show();
        _board.ShowTab(tab);
        _board.Activate();
    }

    public static void OpenClock()
    {
        SetOverlayVisible(true);
        OpenBoard(0);
    }

    public static void NoteKey(int vk, int flags)
    {
        if (!_started || !Settings.HotkeyToggle)
            return;
        if (!IsToggleKey(vk, flags))
        {
            return;
        }

        _numHeld = true;
        var app = Application.Current;
        if (app == null)
            return;
        app.Dispatcher.BeginInvoke(ToggleFromHotkey);
    }

    public static void NoteKeyUp(int vk)
    {
        if (vk is 0x67 or 0x24)
            _numHeld = false;
    }

    public static void SaveSoon()
    {
        if (_save == null)
        {
            try { ClockStore.Save(Settings); } catch { /* диск занят */ }
            return;
        }

        _save.Stop();
        _save.Start();
    }

    public static void ApplyLook()
    {
        _overlay?.ApplyLook();
        ApplyOverlay();
        Changed?.Invoke();
        Arm();
    }

    public static void NotifyData()
    {
        SaveSoon();
        _overlay?.Refresh(force: true);
        Changed?.Invoke();
        Arm();
    }

    public static void NotifyRingClosed(string alarmId)
    {
        var task = Settings.CalendarTasks.FirstOrDefault(item => item.Id == alarmId);
        if (task is not null && LiveTasks.TryGetValue(alarmId, out var live))
        {
            task.ApplyRingResult(live);
            SaveSoon();
        }

        if (_activeId == alarmId)
            _activeId = null;
        if (_ring is not null && _ring.AlarmId == alarmId)
            _ring = null;
        SaveSoon();
        _overlay?.Refresh(force: true);
        _board?.Reload();
        Arm();
    }

    static void ToggleFromHotkey()
    {
        if ((DateTime.UtcNow - _lastToggle).TotalMilliseconds < 350)
            return;
        _lastToggle = DateTime.UtcNow;
        ToggleOverlay();
    }

    static bool IsToggleKey(int vk, int flags)
    {
        if (_numHeld)
            return false;
        if (vk == 0x67)
            return true;
        // Home без расширенного флага это семёрка на цифровой клавиатуре при выключенном NumLock.
        return vk == 0x24 && (flags & 0x01) == 0;
    }

    static void Pulse()
    {
        if (!_started)
            return;

        SyncGame();
        CheckDue();
        _overlay?.Refresh(force: false);
        Arm();
    }

    static void CheckDue()
    {
        var now = DateTime.Now;
        ClockAlarm? due = null;
        foreach (var alarm in Settings.Alarms)
        {
            if (!ClockMath.ShouldFire(alarm, now))
                continue;
            if (_activeId is not null && alarm.Id == _activeId)
                continue;
            due = alarm;
            break;
        }

        ClockTask? dueTask = null;
        if (due is null)
        {
            foreach (var task in Settings.CalendarTasks)
            {
                if (!ClockMath.ShouldFireTask(task, now))
                    continue;
                if (_activeId is not null && task.Id == _activeId)
                    continue;
                dueTask = task;
                break;
            }
        }

        if (due is null && dueTask is null)
            return;

        if (_activeId is not null)
        {
            try { _ring?.ForceClose(); } catch { /* окно уже закрыто */ }
            _ring = null;
            _activeId = null;
        }

        if (dueTask is not null)
        {
            dueTask.LastFiredAt = now;
            dueTask.SnoozeUntil = null;
            due = LiveTask(dueTask);
            due.LastFiredAt = now;
            due.SnoozeUntil = null;
            due.IsEnabled = true;
        }
        else if (due is not null)
        {
            due.LastFiredAt = now;
            due.SnoozeUntil = null;
        }

        if (due is null)
            return;

        _activeId = due.Id;
        SaveSoon();
        try
        {
            _ring = new ClockRingWindow(due, NotifyRingClosed);
            _ring.Show();
            _ring.Activate();
        }
        catch
        {
            _activeId = null;
        }
    }

    static ClockAlarm LiveTask(ClockTask task)
    {
        if (!LiveTasks.TryGetValue(task.Id, out var live))
        {
            live = task.ToRingAlarm();
            LiveTasks[task.Id] = live;
            return live;
        }

        live.Title = string.IsNullOrWhiteSpace(task.Title) ? "Задача" : task.Title.Trim();
        live.Note = task.Note?.Trim() ?? "";
        live.FromCalendar = true;
        live.TrackPath = task.TrackPath ?? "";
        live.VolumePercent = task.VolumePercent;
        live.RepeatMinutes = task.RepeatMinutes;
        live.SnoozeMinutes = task.SnoozeMinutes;
        live.TriggerAt = task.DueAt;
        live.ScheduleMode = task.RepeatYearly ? ClockSchedule.Daily : ClockSchedule.Once;
        live.MotivationEnabled = false;
        return live;
    }

    static void Arm()
    {
        if (_wake == null || !_started)
            return;

        var now = DateTime.Now;
        var wait = TimeSpan.FromMinutes(1);
        var overlayOn = OverlayShown();
        if (overlayOn && Settings.ShowSeconds)
            wait = UntilNextSecond(now);
        else if (overlayOn)
            wait = UntilNextMinute(now);

        var next = ClockMath.NextDue(Settings, now);
        if (next is DateTime due)
        {
            var until = due - now;
            if (until < TimeSpan.Zero)
                until = TimeSpan.FromMilliseconds(200);
            if (until < wait)
                wait = until < TimeSpan.FromMilliseconds(200) ? TimeSpan.FromMilliseconds(200) : until;
        }

        if (Settings.HideInGame)
        {
            var gameWait = TimeSpan.FromSeconds(2);
            if (gameWait < wait)
                wait = gameWait;
        }

        if (wait > TimeSpan.FromMinutes(1) && overlayOn && !Settings.ShowSeconds)
            wait = UntilNextMinute(now);
        if (wait < TimeSpan.FromMilliseconds(120))
            wait = TimeSpan.FromMilliseconds(120);
        if (wait > TimeSpan.FromMinutes(2))
            wait = TimeSpan.FromMinutes(2);

        _wake.Stop();
        _wake.Interval = wait;
        _wake.Start();
    }

    static TimeSpan UntilNextSecond(DateTime now)
    {
        var ms = 1000 - now.Millisecond;
        if (ms < 40)
            ms += 1000;
        return TimeSpan.FromMilliseconds(ms);
    }

    static TimeSpan UntilNextMinute(DateTime now)
    {
        var next = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(1);
        var wait = next - now + TimeSpan.FromMilliseconds(40);
        if (wait < TimeSpan.FromMilliseconds(80))
            wait = TimeSpan.FromMilliseconds(80);
        return wait;
    }

    static bool OverlayShown()
    {
        return Settings.OverlayVisible && !_gameHidden && _overlay is { IsVisible: true };
    }

    static void ApplyOverlay()
    {
        bool want = Settings.OverlayVisible && !_gameHidden;
        if (!want)
        {
            _overlay?.HideCalendarNow();
            _overlay?.Hide();
            return;
        }

        if (_overlay == null)
        {
            _overlay = new ClockOverlayWindow();
            _overlay.Closed += (_, _) => _overlay = null;
        }

        _overlay.ApplyLook();
        _overlay.Refresh(force: true);
        if (!_overlay.IsVisible)
            _overlay.Show();
        _overlay.Topmost = true;
    }

    static void SyncGame()
    {
        bool hide = false;
        if (Settings.HideInGame)
        {
            try { hide = GameFocus.IsPlaying(); }
            catch { hide = false; }
        }

        if (hide == _gameHidden)
            return;
        _gameHidden = hide;
        ApplyOverlay();
    }

    static void OnTimeChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            _overlay?.Refresh(force: true);
            Pulse();
        });
    }

    static void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
            return;
        Application.Current?.Dispatcher.BeginInvoke(Pulse);
    }
}
