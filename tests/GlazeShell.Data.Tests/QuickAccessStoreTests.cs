using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class QuickAccessStoreTests
{
    [TestMethod]
    public void SlotsKeepNumbersAndRestoreOverviewOrTheSelectedSlot()
    {
        WithStore((root, store) =>
        {
            var page = new QuickAccessSlot(3, new("Example", "https://example.test/", true), WebsiteSessionId: Guid.NewGuid());
            var app = new QuickAccessSlot(7, new("Editor", "editor", false), @"C:\Apps\Editor.exe", "Document");
            var layout = new QuickAccessLayout([page, app], 7);
            store.Save(layout);
            var (restored, readOnly) = new QuickAccessStore(root).Load();
            Assert.IsFalse(readOnly);
            Assert.AreEqual(7, restored.SelectedSlot);
            CollectionAssert.AreEqual(new List<QuickAccessSlot> { page, app }, restored.Slots.ToList());

            store.Save(restored.Remove(7));
            var overview = new QuickAccessStore(root).Load().Layout;
            Assert.IsNull(overview.SelectedSlot);
            Assert.AreEqual(3, overview.Slots.Single().Number);
        });
    }

    [TestMethod]
    public void ExistingPinsMigrateAndInvalidSelectionDoesNotOverwriteThem()
    {
        WithStore((root, store) =>
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "quick-access.json"),
                """{"version":1,"entries":[{"name":"Gmail","target":"https://mail.google.com/","isWebsite":true}]}""");
            var migrated = store.Load().Layout;
            Assert.AreEqual(1, migrated.Slots.Single().Number);
            Assert.AreEqual("Gmail", migrated.Slots.Single().Entry.Name);
            Assert.IsNull(migrated.SelectedSlot);
            Assert.ThrowsExactly<ArgumentException>(() => store.Save(migrated with { SelectedSlot = 5 }));
            Assert.AreEqual("Gmail", store.Load().Layout.Slots.Single().Entry.Name);
        });
    }

    [TestMethod]
    public void PrivateSettingPersistsWithoutRemovingPinnedSitesOrApps()
    {
        WithStore((root, store) =>
        {
            var persistent = new QuickAccessSlot(1, new("Inbox", "https://example.test/inbox", true), WebsiteSessionId: Guid.NewGuid());
            var temporary = new QuickAccessSlot(2, persistent.Entry, WebsiteSessionId: Guid.NewGuid(), SaveWebsiteSession: false);
            var app = new QuickAccessSlot(3, new("Editor", "editor", false), @"C:\Apps\Editor.exe", "Document");
            store.Save(new([persistent, temporary, app], 2));
            var (restored, readOnly) = new QuickAccessStore(root).Load();
            Assert.IsFalse(readOnly);
            Assert.AreEqual(2, restored.SelectedSlot);
            Assert.IsTrue(restored.Slots[0].RemembersWebsite);
            Assert.IsFalse(restored.Slots[1].RemembersWebsite);
            Assert.AreEqual(temporary.GetWebsiteProfileName(), restored.Slots[1].GetWebsiteProfileName());
            Assert.AreEqual(app, restored.Slots[2]);
        });
    }

    [TestMethod]
    public void ReplacingSourceKeepsAdjacentSlotsAndPreservesLegacyLoginKey()
    {
        WithStore((root, store) =>
        {
            var existing = new QuickAccessSlot(2, new("Mail", "https://example.test/mail", true));
            var neighbor = new QuickAccessSlot(4, new("Second Mail", "https://example.test/mail", true));
            var layout = new QuickAccessLayout([existing, neighbor], 2);
            var updated = existing.EditWebsite(new("Inbox", "https://example.test/inbox", true));
            store.Save(layout.Put(updated));
            var (read, readOnly) = new QuickAccessStore(root).Load();
            Assert.IsFalse(readOnly);
            Assert.AreEqual(2, read.SelectedSlot);
            Assert.AreEqual(updated.GetWebsiteNavigationName(), read.Slots[0].GetWebsiteNavigationName());
            Assert.AreEqual(existing.GetWebsiteProfileName(), read.Slots[0].GetWebsiteProfileName());
            Assert.AreEqual(neighbor, read.Slots[1]);

            var app = new QuickAccessSlot(2, new("Editor", "editor", false), @"C:\Apps\Editor.exe", "Document");
            store.Save(read.Put(app));
            read = store.Load().Layout;
            Assert.AreEqual(2, read.SelectedSlot);
            Assert.AreEqual(app, read.Slots[0]);
            Assert.AreEqual(neighbor, read.Slots[1]);
        });
    }

    private static void WithStore(Action<string, QuickAccessStore> action)
    {
        var path = Path.Combine(Path.GetTempPath(), "glaze-slots-" + Guid.NewGuid().ToString("N"));
        try { action(path, new QuickAccessStore(path)); }
        finally
        {
            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path)) File.Delete(file);
                Directory.Delete(path);
            }
        }
    }
}
