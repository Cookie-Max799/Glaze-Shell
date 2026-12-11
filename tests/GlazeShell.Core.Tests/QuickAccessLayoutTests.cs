using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class QuickAccessLayoutTests
{
    [TestMethod]
    public void WebsitesUseStableIsolatedProfileNames()
    {
        var entry = new QuickAccessEntry("Mailbox", "https://example.test/mail", true);
        var slot = new QuickAccessSlot(4, entry, WebsiteSessionId: Guid.NewGuid());
        Assert.AreEqual(slot.GetWebsiteProfileName(), (slot with { Entry = entry with { Name = "Renamed" } }).GetWebsiteProfileName());
        Assert.AreNotEqual(slot.GetWebsiteProfileName(), (slot with { Number = 5 }).GetWebsiteProfileName());
        Assert.AreNotEqual(slot.GetWebsiteProfileName(), (slot with { WebsiteSessionId = Guid.NewGuid() }).GetWebsiteProfileName());
        var legacy = slot with { WebsiteSessionId = null };
        Assert.AreEqual(legacy.GetWebsiteProfileName(), new QuickAccessSlot(4, entry).GetWebsiteProfileName());
        Assert.IsLessThanOrEqualTo(64, legacy.GetWebsiteProfileName()!.Length);
        Assert.AreNotEqual(legacy.GetWebsiteProfileName(), (legacy with { Entry = entry with { Target = "https://example.test/other" } }).GetWebsiteProfileName());
        Assert.IsNull((slot with { WebsiteSessionId = Guid.Empty }).GetWebsiteProfileName());
        Assert.IsNull(new QuickAccessSlot(4, new("Editor", "editor", false)).GetWebsiteProfileName());
    }

    [TestMethod]
    public void EditingSameOriginKeepsExistingProfileButStartsFromEditedAddress()
    {
        foreach (var id in new Guid?[] { null, Guid.NewGuid() })
        {
            var existing = new QuickAccessSlot(4, new("Mailbox", "https://example.test/mail", true),
                WebsiteSessionId: id, SaveWebsiteSession: false);
            var edited = existing.EditWebsite(new("Mailbox", "https://example.test/inbox", true));
            Assert.IsTrue(edited.IsValid());
            Assert.AreEqual(existing.GetWebsiteProfileName(), edited.GetWebsiteProfileName());
            Assert.AreNotEqual(existing.GetWebsiteNavigationName(), edited.GetWebsiteNavigationName());
            Assert.AreEqual("https://example.test/inbox", edited.Entry.Target);
            Assert.IsFalse(edited.RemembersWebsite);
            Assert.AreEqual(edited, edited.EditWebsite(edited.Entry));
        }
    }

    [TestMethod]
    public void EditingWebsiteToDifferentOriginDoesNotReuseLogin()
    {
        var existing = new QuickAccessSlot(1, new("Mailbox", "https://example.test/mail", true), WebsiteSessionId: Guid.NewGuid());
        foreach (var target in new[] { "https://other.test/", "http://example.test/", "https://example.test:444/" })
        {
            var edited = existing.EditWebsite(new("New site", target, true));
            Assert.AreEqual(1, edited.Number);
            Assert.IsTrue(edited.IsValid());
            Assert.AreNotEqual(existing.GetWebsiteProfileName(), edited.GetWebsiteProfileName());
            Assert.IsNull(edited.LegacyWebsiteProfileKey);
        }
    }

    [TestMethod]
    public void RestoredWebsiteUsesOnlyCleanHttpsUrlsOnPinnedOrigin()
    {
        var pinned = new Uri("https://example.test/mail");
        Assert.AreEqual(new Uri("https://example.test/folder"), QuickAccessSlot.GetRestorableWebsitePage(pinned, "https://example.test/folder"));
        foreach (var address in new[] { "https://other.test/", "http://example.test/", "https://example.test:444/",
            "https://example.test/?code=one", "https://example.test/#access_token=secret", "https://user@example.test/" })
            Assert.IsNull(QuickAccessSlot.GetRestorableWebsitePage(pinned, address));
    }

    [TestMethod]
    public void ExactWindowSlotRejectsOtherWindowsOfTheSameProcess()
    {
        const string appPath = @"C:\Apps\Browser.exe";
        var slot = new QuickAccessSlot(4, new("Inbox", "browser", false), appPath, "Inbox");
        Assert.IsTrue(slot.Matches(new WindowInfo("A", "Inbox", 6, executablePath: appPath)));
        Assert.IsFalse(slot.Matches(new WindowInfo("B", "Other tab", 6, executablePath: appPath)));
        Assert.IsFalse(slot.Matches(new WindowInfo("C", "Inbox", 6, executablePath: @"C:\Other\Browser.exe")));
    }
}
