using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Zwmenu.Services;

static class ClockStore
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    static ClockSettings? _cache;

    public static string DirectoryPath => MenuStore.DirectoryPath;
    public static string FilePath => Path.Combine(DirectoryPath, "clock.json");

    public static ClockSettings Current
    {
        get
        {
            if (_cache != null)
                return _cache;
            _cache = Load();
            return _cache;
        }
    }

    public static ClockSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var settings = JsonSerializer.Deserialize<ClockSettings>(json, Options);
                if (settings != null)
                {
                    Normalize(settings);
                    return settings;
                }
            }
        }
        catch
        {
            // Битый файл: дальше пробуем старые часы или пустые.
        }

        var imported = ImportOld();
        Normalize(imported);
        try { Save(imported); } catch { /* диск занят: живём в памяти */ }
        return imported;
    }

    public static void Save(ClockSettings settings)
    {
        Normalize(settings);
        Directory.CreateDirectory(DirectoryPath);
        var json = JsonSerializer.Serialize(settings, Options);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, FilePath, overwrite: true);
        _cache = settings;
    }

    public static void Normalize(ClockSettings settings)
    {
        settings.TransparencyPercent = Math.Clamp(settings.TransparencyPercent, 0, 90);
        settings.ScalePercent = Math.Clamp(settings.ScalePercent, 30, 200);
        settings.LookStyle = Math.Clamp(settings.LookStyle, 0, 4);
        settings.Alarms ??= [];
        settings.CalendarTasks ??= [];

        foreach (var task in settings.CalendarTasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id))
                task.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(task.Title))
                task.Title = "Задача";
            task.Note ??= "";
            task.TrackPath ??= "";
            task.VolumePercent = Math.Clamp(task.VolumePercent, 0, 100);
            task.RepeatMinutes = Math.Clamp(task.RepeatMinutes, 1, 60);
            task.SnoozeMinutes = Math.Clamp(task.SnoozeMinutes, 1, 120);
        }

        foreach (var alarm in settings.Alarms)
        {
            if (string.IsNullOrWhiteSpace(alarm.Id))
                alarm.Id = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(alarm.Title))
                alarm.Title = "Будильник";
            alarm.VolumePercent = Math.Clamp(alarm.VolumePercent, 0, 100);
            alarm.RepeatMinutes = Math.Clamp(alarm.RepeatMinutes, 1, 60);
            alarm.SnoozeMinutes = Math.Clamp(alarm.SnoozeMinutes, 1, 120);
            alarm.TrackPath ??= "";
            alarm.MotivationSpeech ??= "";
            alarm.MotivationMessage ??= "";
            alarm.MotivationVoiceIds ??= [];
            alarm.Note ??= "";
            alarm.TelegramChatName ??= "";
            alarm.TelegramChatListText ??= "";
            if (!Enum.IsDefined(alarm.TelegramTarget))
                alarm.TelegramTarget = ClockTelegramTarget.SavedMessages;
            alarm.MotivationWarnAfterSeconds = Math.Clamp(alarm.MotivationWarnAfterSeconds, 1, 120);
            alarm.MotivationSendAfterSeconds = Math.Clamp(alarm.MotivationSendAfterSeconds, 1, 120);
            alarm.MotivationDuckPercent = Math.Clamp(alarm.MotivationDuckPercent, 0, 40);
            if (!Enum.IsDefined(alarm.ScheduleMode))
                alarm.ScheduleMode = ClockSchedule.Once;
        }
    }

    static ClockSettings ImportOld()
    {
        var fresh = new ClockSettings();
        try
        {
            var oldPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "TimeOverlay",
                "settings.json");
            if (!File.Exists(oldPath))
                return fresh;

            var old = JsonSerializer.Deserialize<ClockSettings>(File.ReadAllText(oldPath), Options);
            if (old == null)
                return fresh;

            fresh.TransparencyPercent = old.TransparencyPercent;
            fresh.ScalePercent = old.ScalePercent;
            fresh.WindowLeft = old.WindowLeft;
            fresh.WindowTop = old.WindowTop;
            fresh.Alarms = old.Alarms ?? [];
            fresh.CalendarTasks = old.CalendarTasks ?? [];
            fresh.OverlayVisible = true;
        }
        catch
        {
            // Старые часы не обязательны.
        }

        return fresh;
    }
}
