using GlazeShell.Core.Display;
using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockGroupLayoutTests
{
    [TestMethod]
    public void RespectsNegativeMonitorOriginTaskbarAndDockArtwork()
    {
        var monitor = new MonitorBounds(-1920, -100, 1920, 1080);
        var work = new MonitorBounds(-1920, -100, 1920, 1030);
        var left = DockGroupLayout.Fit(monitor, work, -1250, 580, 48, 1.25, DockGroupSide.Left);
        var right = DockGroupLayout.Fit(monitor, work, -1250, 580, 48, 1.25, DockGroupSide.Right);
        Assert.IsNotNull(left);
        Assert.IsNotNull(right);
        Assert.AreEqual(930, left.Value.Bottom);
        Assert.AreEqual(-1308, left.Value.X + left.Value.Width);
        Assert.AreEqual(-612, right.Value.X);
        Assert.IsTrue(right.Value.Contains(-600, 929, 46));
        Assert.IsFalse(right.Value.Contains(-600, 930, 46));
        Assert.IsFalse(right.Value.Contains(-600, 880, 46));
    }

    [TestMethod]
    public void NoShelfWhenWideDockUsesAvailableArea()
    {
        var monitor = new MonitorBounds(0, 0, 1024, 700);
        Assert.IsNull(DockGroupLayout.Fit(monitor, monitor, 65, 890, 42, 1.5, DockGroupSide.Left));
        Assert.IsNull(DockGroupLayout.Fit(monitor, monitor, 65, 890, 42, 1.5, DockGroupSide.Right));
    }

    [TestMethod]
    public void CardsShrinkWithTheNumberOfCardsAndTheDockWidth()
    {
        var monitor = new MonitorBounds(0, 0, 1920, 1080);
        var work = new MonitorBounds(0, 0, 1920, 1030);
        var one = DockGroupLayout.Pack(monitor, work, 620, 680, 38, 1.25, DockGroupSide.Right, 1, 0);
        var three = DockGroupLayout.Pack(monitor, work, 620, 680, 38, 1.25, DockGroupSide.Right, 3, 0);
        var widerDock = DockGroupLayout.Pack(monitor, work, 515, 890, 38, 1.25, DockGroupSide.Right, 3, 0);
        Assert.IsNotNull(one);
        Assert.IsNotNull(three);
        Assert.IsNotNull(widerDock);
        Assert.IsLessThan(one.Value.Width, three.Value.Width);
        Assert.IsLessThan(three.Value.Width, widerDock.Value.Width);
        Assert.AreEqual(3, three.Value.Count);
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
        var first = DockGroupLayout.Pack(m, work, -1250, 580, 48, 1.25, DockGroupSide.Left, count, 0);
        Assert.IsNotNull(first);
        Assert.IsGreaterThan(1, first.Value.Pages);
        Assert.IsNotNull(first.Value.Pager);
        var visited = 0;
        for (var pageIndex = 0; pageIndex < first.Value.Pages; pageIndex++)
        {
            var page = DockGroupLayout.Pack(m, work, -1250, 580, 48, 1.25, DockGroupSide.Left, count, pageIndex);
            Assert.IsNotNull(page);
            Assert.AreEqual(visited, page.Value.First);
            Assert.AreEqual(first.Value.Width, page.Value.Width);
            var nearest = page.Value.SlotAt(page.Value.Count - 1);
            Assert.AreEqual(-1308, nearest.X + nearest.Width);
            Assert.IsNotNull(page.Value.Pager);
            Assert.IsLessThanOrEqualTo(page.Value.StartX, page.Value.Pager.Value.X + page.Value.Pager.Value.Width);
            visited += page.Value.Count;
        }
        Assert.AreEqual(count, visited);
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
