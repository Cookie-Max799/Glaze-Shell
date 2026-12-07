using System.Drawing;
using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class TaskViewGeometryTests
{
    [TestMethod]
    public void AttachedTrayFitsDesktopCardsAndAvailableWidth()
    {
        Assert.AreEqual(260d, TaskViewGeometry.AttachedTrayWidth(1000, 240, 1, 18, 18));
        Assert.AreEqual(518d, TaskViewGeometry.AttachedTrayWidth(1000, 240, 2, 18, 18));
        Assert.AreEqual(264d, TaskViewGeometry.AttachedTrayWidth(300, 240, 4, 18, 18));
        Assert.AreEqual(0d, TaskViewGeometry.AttachedTrayWidth(300, 240, 0, 18, 18));
    }

    [TestMethod]
    public void FittedDesktopKeepsAspectRatioOnNegativeCoordinateMonitor()
    {
        var monitor = new Rectangle(-1920, 0, 1920, 1080);
        var desktop = TaskViewGeometry.Fit(monitor, new RectangleF(0, 0, 240, 150));
        Assert.AreEqual(new RectangleF(0, 7.5f, 240, 135), desktop);
        Assert.AreEqual(new RectangleF(60, 7.5f, 120, 67.5f),
            TaskViewGeometry.Project(monitor, new Rectangle(-1440, 0, 960, 540), desktop));
    }

    [TestMethod]
    public void CrossingWindowRetainsFullSourceForCorrectClipping()
    {
        var monitor = new Rectangle(1920, -180, 1920, 1080);
        var desktop = new RectangleF(0, 0, 240, 135);
        var projected = TaskViewGeometry.Project(monitor, new Rectangle(1440, -180, 960, 600), desktop);
        Assert.AreEqual(new RectangleF(-60, 0, 120, 75), projected);
        Assert.AreEqual(new RectangleF(0, 0, 60, 75), RectangleF.Intersect(desktop, projected));
        Assert.AreEqual(RectangleF.Empty, TaskViewGeometry.Project(monitor, new Rectangle(0, 0, 480, 320), desktop));
        Assert.AreEqual(RectangleF.Empty, TaskViewGeometry.Project(monitor, new Rectangle(1440, -180, 480, 320), desktop));
    }
}
