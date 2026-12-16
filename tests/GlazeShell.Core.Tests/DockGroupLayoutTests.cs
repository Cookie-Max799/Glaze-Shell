using GlazeShell.Core.Display;
using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockGroupLayoutTests
{
    [TestMethod]
    public void TouchesBothDockEdgesAndRespectsTaskbarOnNegativeMonitor()
    {
        var monitor = new MonitorBounds(-1920, -100, 1920, 1080);
        var work = new MonitorBounds(-1920, -100, 1920, 1030);
        var left = DockGroupLayout.Fit(monitor, work, -1250, 580, 1.25, DockGroupSide.Left);
        var right = DockGroupLayout.Fit(monitor, work, -1250, 580, 1.25, DockGroupSide.Right);
        Assert.IsNotNull(left);
        Assert.IsNotNull(right);
        Assert.AreEqual(930, left.Value.Bottom);
        Assert.AreEqual(-1250, left.Value.X + left.Value.Width);
        Assert.AreEqual(-670, right.Value.X);
        Assert.IsTrue(right.Value.Contains(-600, 929, 46));
        Assert.IsFalse(right.Value.Contains(-600, 930, 46));
        Assert.IsFalse(right.Value.Contains(-600, 880, 46));
    }

    [TestMethod]
    public void NoShelfWhenWideDockUsesAvailableArea()
    {
        var monitor = new MonitorBounds(0, 0, 1024, 700);
        Assert.IsNull(DockGroupLayout.Fit(monitor, monitor, 55, 915, 1.5, DockGroupSide.Left));
        Assert.IsNull(DockGroupLayout.Fit(monitor, monitor, 55, 915, 1.5, DockGroupSide.Right));
    }

    [TestMethod]
    public void CardsShrinkWithTheNumberOfCardsAndTheDockWidth()
    {
        var monitor = new MonitorBounds(0, 0, 1920, 1080);
        var work = new MonitorBounds(0, 0, 1920, 1030);
        var one = DockGroupLayout.Pack(monitor, work, 620, 680, 1.25, DockGroupSide.Right, 1, 0);
        var three = DockGroupLayout.Pack(monitor, work, 620, 680, 1.25, DockGroupSide.Right, 3, 0);
        var widerDock = DockGroupLayout.Pack(monitor, work, 515, 890, 1.25, DockGroupSide.Right, 3, 0);
        Assert.IsNotNull(one);
        Assert.IsNotNull(three);
        Assert.IsNotNull(widerDock);
        Assert.IsLessThan(one.Value.Width, three.Value.Width);
        Assert.IsLessThan(three.Value.Width, widerDock.Value.Width);
        Assert.AreEqual(3, three.Value.Count);
        Assert.AreEqual(1905, one.Value.SlotAt(0).X + one.Value.SlotAt(0).Width);
        Assert.AreEqual(1905, three.Value.SlotAt(2).X + three.Value.SlotAt(2).Width);
        Assert.AreEqual(605, one.Value.SlotAt(0).Width);
        Assert.IsLessThanOrEqualTo(1, Enumerable.Range(0, 3).Select(i => three.Value.SlotAt(i).Width).Max() - three.Value.Width);
        for (var index = 1; index < three.Value.Count; index++)
        {
            var prior = three.Value.SlotAt(index - 1);
            Assert.AreEqual(prior.X + prior.Width + three.Value.Gap, three.Value.SlotAt(index).X);
        }
    }

    [TestMethod]
    public void PagingCoversEveryCardWithoutEnteringTheDock()
    {
        var m = new MonitorBounds(-1920, 0, 1920, 1080);
        var work = new MonitorBounds(-1920, 0, 1920, 1030);
        const int count = 137;
        var first = DockGroupLayout.Pack(m, work, -1250, 580, 1.25, DockGroupSide.Left, count, 0);
        Assert.IsNotNull(first);
        Assert.IsGreaterThan(1, first.Value.Pages);
        Assert.IsNotNull(first.Value.Pager);
        var visited = 0;
        for (var pageIndex = 0; pageIndex < first.Value.Pages; pageIndex++)
        {
            var page = DockGroupLayout.Pack(m, work, -1250, 580, 1.25, DockGroupSide.Left, count, pageIndex);
            Assert.IsNotNull(page);
            Assert.AreEqual(visited, page.Value.First);
            Assert.IsGreaterThanOrEqualTo(first.Value.Width, page.Value.Width);
            var nearest = page.Value.SlotAt(page.Value.Count - 1);
            Assert.AreEqual(-1250, nearest.X + nearest.Width);
            Assert.IsNotNull(page.Value.Pager);
            Assert.AreEqual(-1905, page.Value.Pager.Value.X);
            Assert.AreEqual(page.Value.StartX, page.Value.Pager.Value.X + page.Value.Pager.Value.Width + page.Value.Gap);
            visited += page.Value.Count;
        }
        Assert.AreEqual(count, visited);
    }

    [TestMethod]
    public void IdleStripsStayFullWidthWhenDockOrDesktopIsVisible()
    {
        var slot = new DockGroupSlot(1300, 1080, 600);
        var partial = new DockGroupSlot(1500, 1080, 400);
        var covered = new DockGroupSlot(0, 1080, 0);
        Assert.AreEqual(slot, DockGroupVisibility.IdleSlot(slot, covered, 40, true));
        Assert.AreEqual(slot, DockGroupVisibility.IdleSlot(slot, partial, 40, true));
        Assert.AreEqual(partial, DockGroupVisibility.IdleSlot(slot, partial, 40, false));
        Assert.IsNull(DockGroupVisibility.IdleSlot(slot, covered, 40, false));
    }

    [TestMethod]
    public void EdgeGestureWorksAtPhysicalBottomEvenWithAReservedWorkArea()
    {
        var slot = new DockGroupSlot(-610, 1030, 580);
        var fullscreen = DockGroupVisibility.OverlaySlot(slot, 1080, true);
        var normal = DockGroupVisibility.OverlaySlot(slot, 1080, false);
        Assert.AreEqual(slot, normal);
        Assert.IsTrue(normal.Contains(-300, 1029, 18));
        Assert.IsFalse(normal.Contains(-300, 1079, 18));
        Assert.IsTrue(fullscreen.Contains(-300, 1079, 18));
        Assert.IsFalse(fullscreen.Contains(-680, 1079, 18));
    }

    [TestMethod]
    public void EdgeRevealRequiresOptInAndAnEdgeGestureBeforeHoldingOpen()
    {
        var reveal = new DockGroupEdgeReveal();
        Assert.IsFalse(reveal.Observe(false, true, false, 1000));
        Assert.IsFalse(reveal.Observe(true, false, true, 1100));
        Assert.IsTrue(reveal.Observe(true, true, false, 1200));
        Assert.IsFalse(reveal.TitleAllowed(1270));
        Assert.IsTrue(reveal.TitleAllowed(1380));
        Assert.IsTrue(reveal.Observe(true, false, true, 1500));
        Assert.IsTrue(reveal.Observe(true, false, false, 1750));
        Assert.IsFalse(reveal.Observe(true, false, false, 2000));
        Assert.IsTrue(reveal.Observe(true, true, false, 2100));
        Assert.IsFalse(reveal.Observe(false, false, true, 2150));
    }

    [TestMethod]
    public void DistinguishesLocalFilesAndShortcutsButRejectsRemotePaths()
    {
        const string link = @"C:\Users\me\Desktop\Editor.lnk";
        var id = DockAppGroup.ShortcutId(link);
        Assert.IsNotNull(id);
        Assert.AreEqual(link, DockAppGroup.ShortcutPath(id));
        Assert.IsNull(DockAppGroup.ShortcutId(@"\\server\share\Editor.lnk"));
        Assert.IsNull(DockAppGroup.ShortcutId(@"C:\Users\me\notes.txt"));
        Assert.IsNull(DockAppGroup.ShortcutPath("app-catalog-id"));
        const string file = @"C:\Users\me\notes.txt";
        var fileId = DockAppGroup.LocalEntryId(file);
        Assert.IsNotNull(fileId);
        Assert.AreEqual(file, DockAppGroup.LocalEntryPath(fileId));
        Assert.AreEqual("notes.txt", DockAppGroup.LocalEntryLabel(file));
        Assert.IsNull(DockAppGroup.LocalEntryId(@"\\server\share\notes.txt"));
    }

    [TestMethod]
    public void RemovesDuplicatesAndRejectsNonLocalFolderTargets()
    {
        var group = new DockAppGroup(Guid.NewGuid(), "  Работа  ", DockGroupSide.Left,
            ["editor", "EDITOR", ""], [@"C:\Users\me\Downloads", @"c:\users\me\downloads", @"\\server\share", "relative", "file:foo"]);
        Assert.AreEqual("Работа", group.Name);
        Assert.AreEqual("editor", group.AppIds.Single());
        Assert.AreEqual(@"C:\Users\me\Downloads", group.Folders.Single());
    }
}
