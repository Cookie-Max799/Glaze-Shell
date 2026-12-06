using GlazeShell.Core.Calendar;
using GlazeShell.Data.Persistence;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class CalendarPlannerStoreTests
{
    [TestMethod]
    public void SavesUpdatesAndDeletesPlannerRecordsAcrossInstances()
    {
        var root = Path.Combine(Path.GetTempPath(), "glazeshell-calendar-" + Guid.NewGuid().ToString("N"));
        try
        {
            var date = new DateOnly(2026, 12, 4);
            var original = new PlannerEntry(Guid.NewGuid(), "План", "Моя заметка",
                PlannerEntryKind.Task, PlannerCategory.Study, date, date, new TimeOnly(10, 30));
            var store = new CalendarPlannerStore(root);
            Assert.IsEmpty(store.Load().Entries);
            store.Save([original]);
            var loaded = new CalendarPlannerStore(root).Load();
            Assert.IsNull(loaded.Error);
            Assert.HasCount(1, loaded.Entries);
            Assert.AreEqual(original, loaded.Entries[0]);

            store.Save([original with { Completed = true }]);
            Assert.IsTrue(new CalendarPlannerStore(root).Load().Entries.Single().Completed);

            store.Save([]);
            Assert.IsEmpty(new CalendarPlannerStore(root).Load().Entries);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AcknowledgingOneReminderPersistsWithoutLosingTheNext(bool recurring)
    {
        WithTemporaryCalendar(root =>
        {
            var date = new DateOnly(2026, 12, 4);
            var first = new PlannerEntry(Guid.NewGuid(), "Утренний план", "",
                PlannerEntryKind.Event, PlannerCategory.Personal, date, date,
                recurring ? new TimeOnly(0, 15) : new TimeOnly(9, 0),
                Repeat: recurring ? PlannerRepeat.Daily : PlannerRepeat.None,
                ReminderMinutes: recurring ? 30 : 0);
            var second = first with { Id = Guid.NewGuid(), Title = "Второй план", StartTime = new TimeOnly(9, 15) };
            var now = date.ToDateTime(recurring ? new TimeOnly(23, 45) : new TimeOnly(10, 0));
            var store = new CalendarPlannerStore(root);
            store.Save(recurring ? [first] : [first, second]);

            var initial = new CalendarPlannerStore(root).Load();
            Assert.IsNull(initial.Error);
            var reminders = PlannerSchedule.DueReminders(initial.Entries, now);
            Assert.HasCount(2, reminders);
            store.Save(PlannerSchedule.AcknowledgeReminder(initial.Entries, reminders[0]));

            var restarted = new CalendarPlannerStore(root);
            var loaded = restarted.Load();
            Assert.IsNull(loaded.Error);
            var pending = PlannerSchedule.DueReminders(loaded.Entries, now).Single();
            Assert.AreEqual(reminders[1].Entry.Id, pending.Entry.Id);
            Assert.AreEqual(reminders[1].Occurrence, pending.Occurrence);
            Assert.AreEqual(date, loaded.Entries.Single(entry => entry.Id == first.Id).ReminderAcknowledgedDate);
            restarted.Save(PlannerSchedule.AcknowledgeReminder(loaded.Entries, pending));
            Assert.IsEmpty(PlannerSchedule.DueReminders(new CalendarPlannerStore(root).Load().Entries, now));
        });
    }

    [TestMethod]
    public void InvalidUpdateDoesNotReplaceLastSavedCalendar()
    {
        WithTemporaryCalendar(root =>
        {
            var date = new DateOnly(2026, 12, 4);
            var entry = new PlannerEntry(Guid.NewGuid(), "План", "",
                PlannerEntryKind.Task, PlannerCategory.Study, date, date, ReminderMinutes: 0);
            var store = new CalendarPlannerStore(root);
            store.Save([entry]);

            Assert.ThrowsExactly<ArgumentException>(() => store.Save([entry, entry with { Title = "Дубликат" }]));
            var loaded = new CalendarPlannerStore(root).Load();
            Assert.IsNull(loaded.Error);
            Assert.AreEqual(entry, loaded.Entries.Single());
        });
    }

    private static void WithTemporaryCalendar(Action<string> test)
    {
        var temp = Path.GetFullPath(Path.GetTempPath());
        var root = Path.GetFullPath(Path.Combine(temp, "glazeshell-calendar-" + Guid.NewGuid().ToString("N")));
        Assert.AreEqual(temp.TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(root));
        try
        {
            test(root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void BrokenDocumentReportsReadFailureWithoutOverwritingIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "glazeshell-calendar-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var file = Path.Combine(root, "calendar.json");
            File.WriteAllText(file, "{broken");
            var result = new CalendarPlannerStore(root).Load();
            Assert.IsNotNull(result.Error);
            Assert.IsEmpty(result.Entries);
            Assert.AreEqual("{broken", File.ReadAllText(file));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
