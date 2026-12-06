namespace GlazeShell.Core.Calendar;

public sealed record PlannerReminder(PlannerEntry Entry, DateOnly Occurrence, DateTime DueAt);

public static class PlannerSchedule
{
    public static bool OccursOn(PlannerEntry entry, DateOnly day)
    {
        if (day < entry.StartDate || (entry.RepeatUntil is { } until && day > until))
            return false;

        return entry.Repeat switch
        {
            PlannerRepeat.None => day <= entry.EndDate,
            PlannerRepeat.Daily => true,
            PlannerRepeat.Weekdays => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
            PlannerRepeat.Weekly => day.DayOfWeek == entry.StartDate.DayOfWeek,
            PlannerRepeat.Monthly => day.Day == Math.Min(entry.StartDate.Day, DateTime.DaysInMonth(day.Year, day.Month)),
            PlannerRepeat.Yearly => day.Month == entry.StartDate.Month &&
                day.Day == Math.Min(entry.StartDate.Day, DateTime.DaysInMonth(day.Year, day.Month)),
            _ => false,
        };
    }

    public static PlannerEntry[] AcknowledgeReminder(IEnumerable<PlannerEntry> entries, PlannerReminder reminder)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(reminder);

        return entries.Select(entry => entry.Id == reminder.Entry.Id &&
            (entry.ReminderAcknowledgedDate is not { } last || last < reminder.Occurrence)
            ? entry with { ReminderAcknowledgedDate = reminder.Occurrence }
            : entry).ToArray();
    }

    public static IReadOnlyList<PlannerReminder> DueReminders(IEnumerable<PlannerEntry> entries, DateTime localNow)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var today = DateOnly.FromDateTime(localNow);
        if (today.Year is < 1900 or >= 9999) return [];
        var cutoff = localNow.AddHours(-24);
        var reminders = new List<PlannerReminder>();
        foreach (var entry in entries)
        {
            if (entry.Completed || entry.Kind == PlannerEntryKind.Note || entry.ReminderMinutes is not { } minutes || minutes is < 0 or > 1440) continue;
            for (var offset = -1; offset <= 1; offset++)
            {
                var day = today.AddDays(offset);
                if (entry.Repeat == PlannerRepeat.None ? entry.StartDate != day : !OccursOn(entry, day)) continue;
                if (entry.ReminderAcknowledgedDate is { } acknowledged && day <= acknowledged) continue;
                var due = day.ToDateTime(entry.StartTime ?? new TimeOnly(9, 0)).AddMinutes(-minutes);
                if (due <= localNow && due >= cutoff)
                    reminders.Add(new PlannerReminder(entry, day, due));
            }
        }

        return reminders.OrderBy(reminder => reminder.DueAt).ToArray();
    }
}
