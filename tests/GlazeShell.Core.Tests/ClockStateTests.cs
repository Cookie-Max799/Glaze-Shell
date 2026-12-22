using GlazeShell.Core.Clock;
namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class ClockStateTests
{
    [TestMethod]
    public void ExpirationsAreConsumedOnceAndRecurringAlarmMovesToTomorrow()
    {
        var due = new DateTimeOffset(2026, 12, 10, 7, 0, 0, TimeSpan.Zero);
        var once = new ClockAlarm(Guid.NewGuid(), "Once", 7, 0, false, due);
        var recurring = new ClockAlarm(Guid.NewGuid(), "Daily", 7, 0, true, due);
        var clock = new ClockState(due, null, [once, recurring]);

        var (updated, timer, alarms) = clock.CollectDue(due, TimeZoneInfo.Utc);

        Assert.IsTrue(timer);
        Assert.HasCount(2, alarms);
        Assert.IsNull(updated.TimerEnd);
        Assert.HasCount(1, updated.Alarms);
        Assert.AreEqual(recurring.Id, updated.Alarms[0].Id);
        Assert.AreEqual(due.AddDays(1), updated.Alarms[0].DueAt);
        var repeatedCheck = updated.CollectDue(due, TimeZoneInfo.Utc);
        Assert.IsFalse(repeatedCheck.TimerRang);
        Assert.HasCount(0, repeatedCheck.AlarmsRang);
    }

    [TestMethod]
    public void DueAlarmsAreReportedChronologically()
    {
        var now = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var first = new ClockAlarm(Guid.NewGuid(), "First", 7, 0, false, now.AddHours(-2));
        var second = new ClockAlarm(Guid.NewGuid(), "Second", 8, 0, false, now.AddHours(-1));
        var future = new ClockAlarm(Guid.NewGuid(), "Future", 10, 0, false, now.AddHours(1));
        var clock = new ClockState(null, null, [second, future, first]);

        var (updated, timer, alarms) = clock.CollectDue(now, TimeZoneInfo.Utc);

        Assert.IsFalse(timer);
        CollectionAssert.AreEqual(new[] { first, second }, alarms);
        CollectionAssert.AreEqual(new[] { future }, updated.Alarms);
    }

    [TestMethod]
    public void FutureAlarmAndPausedTimerAreUnchanged()
    {
        var now = new DateTimeOffset(2026, 12, 10, 7, 0, 0, TimeSpan.Zero);
        var upcoming = ClockState.NextAlarm(now, TimeZoneInfo.Utc, 7, 1);
        var clock = new ClockState(null, TimeSpan.FromSeconds(4).Ticks,
            [new ClockAlarm(Guid.NewGuid(), "Alarm", 7, 1, false, upcoming)]);

        Assert.AreEqual(now.AddMinutes(1), upcoming);
        Assert.AreSame(clock, clock.CollectDue(now, TimeZoneInfo.Utc).State);
        Assert.IsTrue(clock.IsValid());
    }

    [TestMethod]
    public void PastAlarmUsesTomorrowAndInvalidStateCannotBePersisted()
    {
        var now = new DateTimeOffset(2026, 12, 10, 23, 55, 0, TimeSpan.Zero);
        var next = ClockState.NextAlarm(now, TimeZoneInfo.Utc, 0, 30);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 11, 0, 30, 0, TimeSpan.Zero), next);
        Assert.IsFalse(new ClockState(next, 1, []).IsValid());
        Assert.IsFalse(new ClockState(null, 0, []).IsValid());
        Assert.IsFalse(new ClockState(null, null,
            [new ClockAlarm(Guid.Empty, "Alarm", 23, 55, false, now)]).IsValid());
    }
}
