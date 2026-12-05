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
