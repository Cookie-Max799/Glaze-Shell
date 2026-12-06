using GlazeShell.Core.Calendar;

namespace GlazeShell.Core.Tests.Calendar;

[TestClass]
public sealed class PlannerScheduleTests
{
    [TestMethod]
    public void DateRangeIncludesBothEndsAndDoesNotTriggerAnotherReminderAfterStart()
    {
        var start = new DateOnly(2026, 12, 4);
        var entry = Entry(start) with { EndDate = start.AddDays(2), ReminderMinutes = 0 };
        Assert.IsTrue(entry.IsValid());
        Assert.IsTrue(PlannerSchedule.OccursOn(entry, start));
        Assert.IsTrue(PlannerSchedule.OccursOn(entry, start.AddDays(2)));
        Assert.IsFalse(PlannerSchedule.OccursOn(entry, start.AddDays(3)));
        Assert.IsEmpty(PlannerSchedule.DueReminders([entry], start.AddDays(2).ToDateTime(new TimeOnly(10, 0))));
    }

    [TestMethod]
    public void MonthlyRepeatClampsInFebruaryWithoutDriftingAndRespectsEnd()
    {
        var january = new DateOnly(2026, 1, 31);
        var entry = Entry(january) with { Repeat = PlannerRepeat.Monthly, RepeatUntil = new DateOnly(2026, 3, 31) };
        Assert.IsTrue(entry.IsValid());
        Assert.IsTrue(PlannerSchedule.OccursOn(entry, new DateOnly(2026, 2, 28)));
        Assert.IsTrue(PlannerSchedule.OccursOn(entry, new DateOnly(2026, 3, 31)));
        Assert.IsFalse(PlannerSchedule.OccursOn(entry, new DateOnly(2026, 3, 28)));
        Assert.IsFalse(PlannerSchedule.OccursOn(entry, new DateOnly(2026, 4, 30)));
    }

    [TestMethod]
    public void RemindersCrossMidnightButDoNotRepeatAfterAcknowledgment()
    {
        var start = new DateOnly(2026, 12, 4);
        var entry = Entry(start) with { StartTime = new TimeOnly(0, 15), ReminderMinutes = 30, Repeat = PlannerRepeat.Daily };
        var localNow = start.AddDays(-1).ToDateTime(new TimeOnly(23, 50));
        var reminders = PlannerSchedule.DueReminders([entry], localNow);
        Assert.HasCount(1, reminders);
        Assert.AreEqual(start, reminders[0].Occurrence);
        Assert.IsEmpty(PlannerSchedule.DueReminders([entry with { ReminderAcknowledgedDate = start }], localNow));
        Assert.HasCount(1, PlannerSchedule.DueReminders([entry with { ReminderAcknowledgedDate = start }], localNow.AddDays(1)));
    }

    [TestMethod]
    public void AcknowledgingDisplayedReminderLeavesAnotherEventUnread()
    {
        var date = new DateOnly(2026, 12, 4);
        var first = Entry(date) with { StartTime = new TimeOnly(9, 0), ReminderMinutes = 0 };
        var second = Entry(date) with { StartTime = new TimeOnly(9, 15), ReminderMinutes = 0 };
        var now = date.ToDateTime(new TimeOnly(10, 0));
        var queue = PlannerSchedule.DueReminders([second, first], now);
        Assert.HasCount(2, queue);
        Assert.AreEqual(first.Id, queue[0].Entry.Id);

        var updated = PlannerSchedule.AcknowledgeReminder([second, first], queue[0]);
        Assert.AreEqual(second.Id, PlannerSchedule.DueReminders(updated, now).Single().Entry.Id);
    }

    [TestMethod]
    public void AcknowledgingOneOccurrenceLeavesNextOccurrenceAcrossMidnight()
    {
        var date = new DateOnly(2026, 12, 4);
        var recurring = Entry(date) with { Repeat = PlannerRepeat.Daily, StartTime = new TimeOnly(0, 15), ReminderMinutes = 30 };
        var now = date.ToDateTime(new TimeOnly(23, 45));
        var queue = PlannerSchedule.DueReminders([recurring], now);
        Assert.HasCount(2, queue);

        var updated = PlannerSchedule.AcknowledgeReminder([recurring], queue[0]);
        Assert.AreEqual(date.AddDays(1), PlannerSchedule.DueReminders(updated, now).Single().Occurrence);

        var caughtUp = PlannerSchedule.AcknowledgeReminder(updated, queue[1]);
        var staleClick = PlannerSchedule.AcknowledgeReminder(caughtUp, queue[0]);
        Assert.IsEmpty(PlannerSchedule.DueReminders(staleClick, now));
    }

    [TestMethod]
    public void ValidationRejectsBackwardsTimesAndRepeatedNotes()
    {
        var start = new DateOnly(2026, 12, 4);
        var entry = Entry(start) with { StartTime = new TimeOnly(14, 30), EndTime = new TimeOnly(13, 30) };
        Assert.IsFalse(entry.IsValid());
        Assert.IsTrue((entry with { EndDate = start.AddDays(1) }).IsValid());
        Assert.IsFalse((Entry(start) with { Kind = PlannerEntryKind.Note, Repeat = PlannerRepeat.Daily }).IsValid());
    }

    private static PlannerEntry Entry(DateOnly date) =>
        new(Guid.NewGuid(), "План", "Заметка", PlannerEntryKind.Event, PlannerCategory.Personal, date, date);
}
