using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Zwmenu.Services;

namespace Zwmenu.Overlay;

/// <summary>Звонок поверх всего. Пока не выключат, трек повторяется.</summary>
sealed class ClockRingWindow : Window
{
    readonly ClockAlarm _alarm;
    readonly Action<string> _onClosed;
    readonly ClockSound _player = new();
    readonly MediaPlayer _clipPlayer = new();
    readonly Queue<string> _clipQueue = new();
    readonly DispatcherTimer _repeatWatch = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer _motivationTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly TextBlock _hint;
    readonly TextBlock _time;
    bool _allowClose;
    bool _motivationCancelled;
    int _motivationStep;
    int _secondsLeft;
    DateTime? _nextRestartAt;

    public string AlarmId => _alarm.Id;

    public ClockRingWindow(ClockAlarm alarm, Action<string> onClosed)
    {
        _alarm = alarm;
        _onClosed = onClosed;
        Title = alarm.FromCalendar ? "Задача" : "Будильник";
        Width = 420;
        Height = string.IsNullOrWhiteSpace(alarm.Note) ? 300 : 340;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        TemplateTheme.ApplyChrome(this);

        var header = new TextBlock
        {
            Text = alarm.FromCalendar ? "ЗАДАЧА" : "БУДИЛЬНИК",
            Foreground = TemplateTheme.Brush(TemplateTheme.AccentText),
            FontSize = 13,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center
        };
        var title = new TextBlock
        {
            Text = alarm.Title,
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        var note = new TextBlock
        {
            Text = alarm.Note?.Trim() ?? "",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 13,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = string.IsNullOrWhiteSpace(alarm.Note) ? Visibility.Collapsed : Visibility.Visible
        };
        _time = new TextBlock
        {
            Text = DateTime.Now.ToString("HH:mm"),
            Foreground = TemplateTheme.Brush(TemplateTheme.Fg),
            FontSize = 52,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        _hint = new TextBlock
        {
            Text = alarm.MotivationEnabled
                ? "Мотивация включена: лучше встань"
                : "После трека повтор через " + alarm.RepeatMinutes + " мин, пока не выключишь",
            Foreground = TemplateTheme.Brush(TemplateTheme.FgDim),
            FontSize = 12,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = true };
        var snooze = TemplateTheme.Pill("Отложить", Snooze);
        var stop = TemplateTheme.Pill("Выключить", StopRing, accent: true);
        snooze.Margin = new Thickness(0, 0, 8, 0);
        stop.Margin = new Thickness(0);
        DockPanel.SetDock(snooze, Dock.Left);
        buttons.Children.Add(snooze);
        buttons.Children.Add(stop);

        var body = new StackPanel { Margin = new Thickness(22) };
        body.Children.Add(header);
        body.Children.Add(title);
        body.Children.Add(note);
        body.Children.Add(_time);
        body.Children.Add(_hint);
        body.Children.Add(buttons);

        var root = new DockPanel();
        var bar = TemplateTheme.TitleBar(Title);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(TemplateTheme.Frame(body, new Thickness(0), 0));
        Content = root;

        Closing += (_, e) =>
        {
            if (!_allowClose)
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            CancelMotivation();
            _repeatWatch.Stop();
            _motivationTimer.Stop();
            try { _clipPlayer.Stop(); _clipPlayer.Close(); } catch { /* плеер уже закрыт */ }
            _player.Dispose();
            _onClosed(_alarm.Id);
        };
        Loaded += (_, _) =>
        {
            RestartSound();
            StartMotivation();
            _repeatWatch.Start();
        };

        _repeatWatch.Tick += (_, _) => OnRepeatWatch();
        _player.Ended += () => Dispatcher.BeginInvoke(ScheduleRepeatFromNow);
        _clipPlayer.MediaEnded += (_, _) => Dispatcher.BeginInvoke(PlayNextClipOrContinue);
        _clipPlayer.MediaFailed += (_, _) => Dispatcher.BeginInvoke(PlayNextClipOrContinue);
        _motivationTimer.Tick += (_, _) => MotivationTick();
    }

    public void ForceClose()
    {
        if (_allowClose)
            return;
        CancelMotivation();
        _player.Stop();
        _repeatWatch.Stop();
        _nextRestartAt = null;
        _allowClose = true;
        Close();
    }

    void Snooze()
    {
        CancelMotivation();
        _player.Stop();
        _repeatWatch.Stop();
        _alarm.SnoozeUntil = DateTime.Now.AddMinutes(Math.Max(1, _alarm.SnoozeMinutes));
        _alarm.LastFiredAt = DateTime.Now;
        _allowClose = true;
        Close();
    }

    void StopRing()
    {
        CancelMotivation();
        _player.Stop();
        _repeatWatch.Stop();
        _alarm.SnoozeUntil = null;
        _alarm.LastFiredAt = DateTime.Now;
        if (_alarm.ScheduleMode == ClockSchedule.Once)
            _alarm.IsEnabled = false;
        _allowClose = true;
        Close();
    }

    void RestartSound()
    {
        _nextRestartAt = null;
        _time.Text = DateTime.Now.ToString("HH:mm");
        _player.Play(_alarm.TrackPath, _alarm.VolumePercent, loop: false);
    }

    void ScheduleRepeatFromNow()
    {
        if (_allowClose)
            return;
        _nextRestartAt = DateTime.Now.AddMinutes(Math.Max(1, _alarm.RepeatMinutes));
        _hint.Text = "Повтор в " + _nextRestartAt.Value.ToString("HH:mm");
    }

    void OnRepeatWatch()
    {
        _time.Text = DateTime.Now.ToString("HH:mm");
        if (_nextRestartAt is DateTime at && DateTime.Now >= at)
            RestartSound();
    }

    void StartMotivation()
    {
        if (!_alarm.MotivationEnabled)
            return;
        _motivationCancelled = false;
        _motivationStep = 0;
        _secondsLeft = Math.Max(1, _alarm.MotivationWarnAfterSeconds);
        _hint.Text = "Мотивация через " + _secondsLeft + " сек";
        _motivationTimer.Start();
    }

    void CancelMotivation()
    {
        _motivationCancelled = true;
        _motivationTimer.Stop();
        try { _clipPlayer.Stop(); } catch { /* уже стоп */ }
    }

    void MotivationTick()
    {
        if (_motivationCancelled || _allowClose)
        {
            _motivationTimer.Stop();
            return;
        }

        _secondsLeft--;
        if (_secondsLeft > 0)
        {
            if (_motivationStep == 0)
                _hint.Text = "Мотивация через " + _secondsLeft + " сек";
            else if (_motivationStep == 1)
                _hint.Text = "Пишу в " + _alarm.ResolveTelegramChat() + " через " + _secondsLeft + " сек";
            return;
        }

        if (_motivationStep == 0)
        {
            _motivationStep = 1;
            _motivationTimer.Stop();
            BeginVoiceClips();
            return;
        }

        if (_motivationStep != 1)
            return;

        _motivationStep = 2;
        _motivationTimer.Stop();
        _hint.Text = "Открываю телеграм";
        var chat = _alarm.ResolveTelegramChat();
        var message = _alarm.ResolveTelegramMessage();
        Task.Run(() =>
        {
            var ok = false;
            try { ok = ClockTelegram.TrySend(chat, message); }
            catch { ok = false; }
            Dispatcher.BeginInvoke(() =>
            {
                if (_motivationCancelled || _allowClose)
                    return;
                _hint.Text = ok
                    ? "Отправлено: " + chat
                    : "Телеграм не открылся. Но ты всё равно вставай.";
                ResumeAlarmTrack();
            });
        });
    }

    void BeginVoiceClips()
    {
        _clipQueue.Clear();
        var library = ClockVoices.Load();
        var selected = _alarm.MotivationVoiceIds ?? [];
        IEnumerable<ClockVoiceClip> clips = selected.Count > 0
            ? library.Where(c => selected.Contains(c.Id))
            : library;
        if (!_alarm.MotivationPlayAllClips)
            clips = clips.Take(1);

        foreach (var clip in clips)
        {
            var path = ClockVoices.PathOf(clip);
            if (File.Exists(path))
                _clipQueue.Enqueue(path);
        }

        if (_clipQueue.Count == 0)
        {
            _hint.Text = "Записанных фраз нет. Жду отправки.";
            StartSendCountdown();
            return;
        }

        _player.Pause();
        _player.SetVolumePercent(0);
        _hint.Text = "Играют твои фразы";
        PlayNextClipOrContinue();
    }

    void PlayNextClipOrContinue()
    {
        if (_motivationCancelled || _allowClose)
            return;
        if (_clipQueue.Count == 0)
        {
            StartSendCountdown();
            return;
        }

        var path = _clipQueue.Dequeue();
        try
        {
            _clipPlayer.Stop();
            _clipPlayer.Open(new Uri(path, UriKind.Absolute));
            _clipPlayer.Volume = 1.0;
            _clipPlayer.Play();
        }
        catch
        {
            PlayNextClipOrContinue();
        }
    }

    void StartSendCountdown()
    {
        _motivationStep = 1;
        _secondsLeft = Math.Max(1, _alarm.MotivationSendAfterSeconds);
        _hint.Text = "Пишу в " + _alarm.ResolveTelegramChat() + " через " + _secondsLeft + " сек";
        _motivationTimer.Start();
    }

    void ResumeAlarmTrack()
    {
        _player.SetVolumePercent(_alarm.VolumePercent);
        if (!_player.TryResume() && _player.HasEnded)
            ScheduleRepeatFromNow();
    }
}
