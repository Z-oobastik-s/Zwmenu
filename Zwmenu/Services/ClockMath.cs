namespace Zwmenu.Services;

/// <summary>Когда звонить. Считает без таймера и без окна, поэтому это можно проверить заранее.</summary>
static class ClockMath
{
    public static bool ShouldFire(ClockAlarm alarm, DateTime now)
    {
        if (!alarm.IsEnabled)
            return false;

        if (alarm.SnoozeUntil is DateTime snooze)
            return now >= snooze && !FiredInSameMinute(alarm.LastFiredAt, now);

        return alarm.ScheduleMode switch
        {
            ClockSchedule.Daily => ShouldFireClock(alarm, now, weekday: false, monthDay: false),
            ClockSchedule.Monthly => ShouldFireClock(alarm, now, weekday: false, monthDay: true),
            ClockSchedule.Weekdays => ShouldFireClock(alarm, now, weekday: true, monthDay: false),
            _ => ShouldFireOnce(alarm, now)
        };
    }

    public static bool ShouldFireTask(ClockTask task, DateTime now)
    {
        if (!task.IsEnabled)
            return false;

        if (task.SnoozeUntil is DateTime snooze)
            return now >= snooze && !FiredInSameMinute(task.LastFiredAt, now);

        if (task.RepeatYearly)
        {
            var day = Math.Min(task.DueAt.Day, DateTime.DaysInMonth(now.Year, task.DueAt.Month));
            if (now.Month != task.DueAt.Month || now.Day != day)
                return false;
            if (task.LastFiredAt is DateTime yearlyFired && yearlyFired.Year == now.Year)
                return false;
            return PassedToday(task.DueAt, now);
        }

        if (now.Date != task.DueAt.Date)
            return false;
        if (task.LastFiredAt is DateTime fired && fired.Date == now.Date)
            return false;
        return PassedToday(task.DueAt, now);
    }

    public static DateTime? NextDue(ClockSettings settings, DateTime now)
    {
        DateTime? best = null;
        foreach (var alarm in settings.Alarms)
        {
            var next = NextAlarm(alarm, now);
            if (next is DateTime at && (best is null || at < best))
                best = at;
        }

        foreach (var task in settings.CalendarTasks)
        {
            var next = NextTask(task, now);
            if (next is DateTime at && (best is null || at < best))
                best = at;
        }

        return best;
    }

    public static string NextLabel(ClockSettings settings, DateTime now)
    {
        DateTime? best = null;
        string title = "";
        foreach (var alarm in settings.Alarms)
        {
            var next = NextAlarm(alarm, now);
            if (next is not DateTime at)
                continue;
            if (best is null || at < best)
            {
                best = at;
                title = string.IsNullOrWhiteSpace(alarm.Title) ? "Будильник" : alarm.Title.Trim();
            }
        }

        foreach (var task in settings.CalendarTasks)
        {
            var next = NextTask(task, now);
            if (next is not DateTime at)
                continue;
            if (best is null || at < best)
            {
                best = at;
                title = string.IsNullOrWhiteSpace(task.Title) ? "Задача" : task.Title.Trim();
            }
        }

        if (best is not DateTime when)
            return "";
        if (when.Date == now.Date)
            return title + "  " + when.ToString("HH:mm");
        if (when.Date == now.Date.AddDays(1))
            return title + "  завтра " + when.ToString("HH:mm");
        return title + "  " + when.ToString("dd.MM HH:mm");
    }

    public static DateTime? NextAlarm(ClockAlarm alarm, DateTime now)
    {
        if (!alarm.IsEnabled)
            return null;
        if (alarm.SnoozeUntil is DateTime snooze && snooze > now)
            return snooze;

        return alarm.ScheduleMode switch
        {
            ClockSchedule.Daily => NextDaily(alarm, now, weekday: false, monthDay: false),
            ClockSchedule.Monthly => NextDaily(alarm, now, weekday: false, monthDay: true),
            ClockSchedule.Weekdays => NextDaily(alarm, now, weekday: true, monthDay: false),
            _ => NextOnce(alarm, now)
        };
    }

    public static DateTime? NextTask(ClockTask task, DateTime now)
    {
        if (!task.IsEnabled)
            return null;
        if (task.SnoozeUntil is DateTime snooze && snooze > now)
            return snooze;

        if (task.RepeatYearly)
        {
            for (int year = now.Year; year <= now.Year + 2; year++)
            {
                int day = Math.Min(task.DueAt.Day, DateTime.DaysInMonth(year, task.DueAt.Month));
                var at = new DateTime(year, task.DueAt.Month, day, task.DueAt.Hour, task.DueAt.Minute, 0);
                if (at < now && year == now.Year && task.LastFiredAt is DateTime fired && fired.Year == now.Year)
                    continue;
                if (at >= now || (at.Date == now.Date && PassedToday(task.DueAt, now)
                    && !(task.LastFiredAt is DateTime y && y.Year == now.Year)))
                    return at > now ? at : now;
            }

            return null;
        }

        if (task.LastFiredAt is DateTime onceFired && onceFired.Date == task.DueAt.Date)
            return null;
        if (task.DueAt.Date < now.Date)
            return null;
        return task.DueAt > now ? task.DueAt : now;
    }

    public static void SelfCheck()
    {
        var now = new DateTime(2026, 3, 10, 7, 30, 12);
        var daily = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Daily,
            TriggerAt = new DateTime(2026, 1, 1, 7, 30, 0),
            IsEnabled = true
        };
        if (!ShouldFire(daily, now))
            throw new InvalidOperationException("часы: ежедневный звонок в свою минуту");

        daily.LastFiredAt = now;
        if (ShouldFire(daily, now))
            throw new InvalidOperationException("часы: повтор в ту же минуту");

        var week = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Weekdays,
            TriggerAt = new DateTime(2026, 1, 1, 7, 30, 0),
            Saturday = false,
            Sunday = false,
            IsEnabled = true
        };
        var saturday = new DateTime(2026, 3, 14, 7, 30, 0);
        if (ShouldFire(week, saturday))
            throw new InvalidOperationException("часы: суббота без галочки");

        var once = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Once,
            TriggerAt = new DateTime(2026, 3, 10, 7, 0, 0),
            IsEnabled = true
        };
        if (!ShouldFire(once, now))
            throw new InvalidOperationException("часы: одноразовый после срока");
        once.LastFiredAt = new DateTime(2026, 3, 10, 7, 0, 2);
        if (ShouldFire(once, now))
            throw new InvalidOperationException("часы: одноразовый уже звенел");

        var snooze = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Daily,
            TriggerAt = new DateTime(2026, 1, 1, 7, 30, 0),
            LastFiredAt = now,
            SnoozeUntil = now.AddMinutes(5),
            IsEnabled = true
        };
        if (ShouldFire(snooze, now.AddMinutes(2)))
            throw new InvalidOperationException("часы: отложенный ещё рано");
        if (!ShouldFire(snooze, now.AddMinutes(5)))
            throw new InvalidOperationException("часы: отложенный пора");

        var month = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Monthly,
            TriggerAt = new DateTime(2026, 1, 31, 9, 0, 0),
            IsEnabled = true
        };
        var feb = new DateTime(2026, 2, 28, 9, 0, 4);
        if (!ShouldFire(month, feb))
            throw new InvalidOperationException("часы: 31 число в коротком месяце");

        var missed = new ClockAlarm
        {
            ScheduleMode = ClockSchedule.Daily,
            TriggerAt = new DateTime(2026, 1, 1, 7, 30, 0),
            IsEnabled = true
        };
        if (!ShouldFire(missed, new DateTime(2026, 3, 10, 7, 45, 0)))
            throw new InvalidOperationException("часы: пропущенный звонок после сна");

        var task = new ClockTask
        {
            DueAt = new DateTime(2026, 3, 10, 8, 15, 0),
            RepeatYearly = true,
            IsEnabled = true
        };
        if (!ShouldFireTask(task, new DateTime(2027, 3, 10, 8, 15, 1)))
            throw new InvalidOperationException("часы: ежегодная задача");

        var settings = new ClockSettings { Alarms = [daily] };
        daily.LastFiredAt = null;
        var next = NextDue(settings, new DateTime(2026, 3, 10, 7, 0, 0));
        if (next is not DateTime due || due.Hour != 7 || due.Minute != 30)
            throw new InvalidOperationException("часы: ближайший срок");
    }

    static bool ShouldFireOnce(ClockAlarm alarm, DateTime now)
    {
        if (now < alarm.TriggerAt)
            return false;
        if (alarm.LastFiredAt is DateTime fired && fired >= alarm.TriggerAt)
            return false;
        return true;
    }

    static bool ShouldFireClock(ClockAlarm alarm, DateTime now, bool weekday, bool monthDay)
    {
        if (weekday && !alarm.IsWeekdayEnabled(now.DayOfWeek))
            return false;

        if (monthDay)
        {
            var day = Math.Clamp(alarm.TriggerAt.Day, 1, DateTime.DaysInMonth(now.Year, now.Month));
            if (now.Day != day)
                return false;
        }

        if (!PassedToday(alarm.TriggerAt, now))
            return false;

        if (FiredForThisOccurrence(alarm.LastFiredAt, now, alarm.TriggerAt))
            return false;

        return true;
    }

    static bool PassedToday(DateTime triggerAt, DateTime now)
    {
        var at = new DateTime(now.Year, now.Month, now.Day, triggerAt.Hour, triggerAt.Minute, 0);
        return now >= at;
    }

    static bool FiredForThisOccurrence(DateTime? lastFiredAt, DateTime now, DateTime triggerAt)
    {
        if (lastFiredAt is not DateTime fired)
            return false;
        var at = new DateTime(now.Year, now.Month, now.Day, triggerAt.Hour, triggerAt.Minute, 0);
        return fired >= at && fired.Date == now.Date;
    }

    static bool FiredInSameMinute(DateTime? lastFiredAt, DateTime now)
    {
        if (lastFiredAt is not DateTime fired)
            return false;
        return fired.Year == now.Year &&
               fired.Month == now.Month &&
               fired.Day == now.Day &&
               fired.Hour == now.Hour &&
               fired.Minute == now.Minute;
    }

    static DateTime? NextOnce(ClockAlarm alarm, DateTime now)
    {
        if (alarm.LastFiredAt is DateTime fired && fired >= alarm.TriggerAt)
            return null;
        return alarm.TriggerAt > now ? alarm.TriggerAt : now;
    }

    static DateTime? NextDaily(ClockAlarm alarm, DateTime now, bool weekday, bool monthDay)
    {
        for (int i = 0; i < 400; i++)
        {
            var day = now.Date.AddDays(i);
            if (weekday && !alarm.IsWeekdayEnabled(day.DayOfWeek))
                continue;
            if (monthDay)
            {
                var want = Math.Clamp(alarm.TriggerAt.Day, 1, DateTime.DaysInMonth(day.Year, day.Month));
                if (day.Day != want)
                    continue;
            }

            var at = new DateTime(day.Year, day.Month, day.Day, alarm.TriggerAt.Hour, alarm.TriggerAt.Minute, 0);
            if (i == 0)
            {
                if (FiredForThisOccurrence(alarm.LastFiredAt, now, alarm.TriggerAt))
                    continue;
                if (now >= at)
                    return now;
                return at;
            }

            return at;
        }

        return null;
    }
}
