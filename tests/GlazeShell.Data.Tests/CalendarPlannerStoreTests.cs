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
