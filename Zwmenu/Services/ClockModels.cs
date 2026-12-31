namespace Zwmenu.Services;

public enum ClockSchedule
{
    Once = 0,
    Daily = 1,
    Monthly = 2,
    Weekdays = 3
}

public enum ClockTelegramTarget
{
    SavedMessages = 0,
    SpecificChat = 1,
    RandomFromList = 2
}

public sealed class ClockAlarm
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Будильник";
    public bool IsEnabled { get; set; } = true;
    public ClockSchedule ScheduleMode { get; set; } = ClockSchedule.Once;
    public DateTime TriggerAt { get; set; } = DateTime.Now.AddHours(1);
    public int VolumePercent { get; set; } = 80;
    public string TrackPath { get; set; } = "";
    public int RepeatMinutes { get; set; } = 2;
    public int SnoozeMinutes { get; set; } = 5;
    public DateTime? LastFiredAt { get; set; }
    public DateTime? SnoozeUntil { get; set; }
    public bool Monday { get; set; } = true;
    public bool Tuesday { get; set; } = true;
    public bool Wednesday { get; set; } = true;
    public bool Thursday { get; set; } = true;
    public bool Friday { get; set; } = true;
    public bool Saturday { get; set; }
    public bool Sunday { get; set; }
    public bool MotivationEnabled { get; set; }
    public int MotivationWarnAfterSeconds { get; set; } = 8;
    public int MotivationSendAfterSeconds { get; set; } = 10;
    public int MotivationDuckPercent { get; set; } = 5;
    public string MotivationSpeech { get; set; } =
        "Вставай. Если не выключишь будильник, через десять секунд сообщение уйдёт в избранное телеграма.";
    public string MotivationMessage { get; set; } = "Будильник: я снова проспал.";
    public List<string> MotivationVoiceIds { get; set; } = [];
    public bool MotivationPlayAllClips { get; set; } = true;
    public ClockTelegramTarget TelegramTarget { get; set; } = ClockTelegramTarget.SavedMessages;
    public string TelegramChatName { get; set; } = "";
    public string TelegramChatListText { get; set; } = "";
    public string Note { get; set; } = "";
    public bool FromCalendar { get; set; }

    public bool IsWeekdayEnabled(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => Monday,
        DayOfWeek.Tuesday => Tuesday,
        DayOfWeek.Wednesday => Wednesday,
        DayOfWeek.Thursday => Thursday,
        DayOfWeek.Friday => Friday,
        DayOfWeek.Saturday => Saturday,
        DayOfWeek.Sunday => Sunday,
        _ => false
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string ScheduleLabel => ScheduleMode switch
    {
        ClockSchedule.Daily => "каждый день",
        ClockSchedule.Monthly => "каждый месяц, " + TriggerAt.Day + " число",
        ClockSchedule.Weekdays => "по дням недели",
        _ => "один раз"
    };

    public string ResolveTelegramChat()
    {
        return TelegramTarget switch
        {
            ClockTelegramTarget.SpecificChat =>
                string.IsNullOrWhiteSpace(TelegramChatName) ? "Избранное" : TelegramChatName.Trim(),
            ClockTelegramTarget.RandomFromList => PickRandom(ParseLines(TelegramChatListText)) ?? "Избранное",
            _ => "Избранное"
        };
    }

    public string ResolveTelegramMessage()
    {
        var text = MotivationMessage?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(text))
            return "Будильник: я проспал.";

        // Варианты режутся по уже записанной строке из трёх минусов.
        var options = text
            .Replace("\r\n", "\n")
            .Split("\n---\n", StringSplitOptions.None)
            .Select(part => part.Trim())
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .ToList();
        if (options.Count <= 1)
            return options.Count == 0 ? text : options[0];
        return PickRandom(options) ?? options[0];
    }

    static List<string> ParseLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        return text
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToList();
    }

    static string? PickRandom(List<string> items)
    {
        if (items.Count == 0)
            return null;
        return items[Random.Shared.Next(items.Count)];
    }
}

public sealed class ClockTask
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Задача";
    public string Note { get; set; } = "";
    public DateTime DueAt { get; set; } = DateTime.Now.AddHours(1);
    public bool IsEnabled { get; set; } = true;
    public bool RepeatYearly { get; set; }
    public int VolumePercent { get; set; } = 80;
    public string TrackPath { get; set; } = "";
    public int RepeatMinutes { get; set; } = 2;
    public int SnoozeMinutes { get; set; } = 5;
    public DateTime? LastFiredAt { get; set; }
    public DateTime? SnoozeUntil { get; set; }

    public bool MatchesDate(DateTime date)
    {
        if (RepeatYearly)
        {
            var day = Math.Min(DueAt.Day, DateTime.DaysInMonth(date.Year, DueAt.Month));
            return date.Month == DueAt.Month && date.Day == day;
        }

        return DueAt.Date == date.Date;
    }

    public ClockAlarm ToRingAlarm()
    {
        return new ClockAlarm
        {
            Id = Id,
            Title = string.IsNullOrWhiteSpace(Title) ? "Задача" : Title.Trim(),
            Note = Note?.Trim() ?? "",
            FromCalendar = true,
            IsEnabled = true,
            ScheduleMode = RepeatYearly ? ClockSchedule.Daily : ClockSchedule.Once,
            TriggerAt = DueAt,
            VolumePercent = VolumePercent,
            TrackPath = TrackPath ?? "",
            RepeatMinutes = RepeatMinutes,
            SnoozeMinutes = SnoozeMinutes,
            LastFiredAt = LastFiredAt,
            SnoozeUntil = SnoozeUntil,
            MotivationEnabled = false
        };
    }

    public void ApplyRingResult(ClockAlarm alarm)
    {
        LastFiredAt = alarm.LastFiredAt;
        SnoozeUntil = alarm.SnoozeUntil;
        if (!RepeatYearly)
            IsEnabled = alarm.IsEnabled;
    }
}

public sealed class ClockSettings
{
    public int TransparencyPercent { get; set; } = 35;
    public int ScalePercent { get; set; } = 100;
    public int LookStyle { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool OverlayVisible { get; set; } = true;
    public bool ShowSeconds { get; set; }
    public bool HideInGame { get; set; }
    public bool HotkeyToggle { get; set; } = true;
    public List<ClockAlarm> Alarms { get; set; } = [];
    public List<ClockTask> CalendarTasks { get; set; } = [];
}
