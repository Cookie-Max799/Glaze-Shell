namespace GlazeShell.Core.Clock;

public sealed record ClockAlarm(Guid Id, string Name, int Hour, int Minute, bool Repeat, DateTimeOffset DueAt);

public sealed record ClockState(DateTimeOffset? TimerEnd, long? TimerPausedTicks, ClockAlarm[] Alarms)
{
    public const int AlarmLimit = 32;
    public static readonly TimeSpan MaximumTimer = TimeSpan.FromHours(24);

    public static ClockState Empty => new(null, null, []);

    public bool IsValid() =>
        (TimerEnd is null || TimerPausedTicks is null) &&
        (TimerPausedTicks is null || TimerPausedTicks > 0 && TimerPausedTicks <= MaximumTimer.Ticks) &&
        Alarms is { Length: <= AlarmLimit } &&
        Alarms.All(alarm => alarm is { Id: var id, Name: { Length: > 0 and <= 48 }, Hour: >= 0 and < 24, Minute: >= 0 and < 60 }
                           && id != Guid.Empty && !string.IsNullOrWhiteSpace(alarm.Name)) &&
        Alarms.Select(alarm => alarm.Id).Distinct().Count() == Alarms.Length;

    public static DateTimeOffset NextAlarm(DateTimeOffset now, TimeZoneInfo zone, int hour, int minute)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var candidate = local.Date.AddHours(hour).AddMinutes(minute);
        while (true)
        {
            // The first valid minute after a spring-forward gap is preferable to skipping the day.
            var time = candidate;
            while (zone.IsInvalidTime(time)) time = time.AddMinutes(1);
            // During a repeated hour, consistently use the earlier occurrence.
            var offset = zone.IsAmbiguousTime(time) ? zone.GetAmbiguousTimeOffsets(time).Max() : zone.GetUtcOffset(time);
            var due = new DateTimeOffset(time, offset);
            if (due > now) return due;
            candidate = candidate.AddDays(1);
        }
    }

    public (ClockState State, bool TimerRang, ClockAlarm[] AlarmsRang) CollectDue(DateTimeOffset now, TimeZoneInfo zone)
    {
        var timerRang = TimerEnd is { } end && end <= now;
        var due = Alarms.Where(alarm => alarm.DueAt <= now).OrderBy(alarm => alarm.DueAt).ToArray();
        if (!timerRang && due.Length == 0) return (this, false, []);

        var next = Alarms.Where(alarm => alarm.DueAt > now).ToList();
        foreach (var alarm in due.Where(alarm => alarm.Repeat))
        {
            var nextDue = NextAlarm(now, zone, alarm.Hour, alarm.Minute);
            next.Add(alarm with { DueAt = nextDue });
        }
        return (this with { TimerEnd = timerRang ? null : TimerEnd, Alarms = [.. next] }, timerRang, due);
    }
}
