using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfPlacementTests
{
    private static readonly Rectangle Work = new(0, 0, 1920, 1040);
    private static readonly Size Panel = new(370, 340);

    [TestMethod]
    public void FloatingShelfReturnsToItsExactSpotWhenBarLeaves()
    {
        var requested = new Point(90, 8);
        Assert.AreEqual(new Point(90, 44), ShelfPlacement.Resolve(requested, Panel, Work, new Rectangle(0, 0, 1920, 38), 6));
        Assert.AreEqual(new Point(90, 20), ShelfPlacement.Resolve(requested, Panel, Work, new Rectangle(0, 0, 1920, 14), 6));
        Assert.AreEqual(requested, ShelfPlacement.Resolve(requested, Panel, Work, Rectangle.Empty, 6));
    }

    [TestMethod]
    public void FloatingShelfAwayFromBarDoesNotMove()
    {
        var requested = new Point(90, 130);
        Assert.AreEqual(requested, ShelfPlacement.Resolve(requested, Panel, Work, new Rectangle(0, 0, 1920, 38), 6));
        var leftWork = new Rectangle(-1920, 0, 1920, 1040);
        var leftPosition = new Point(-500, 10);
        Assert.AreEqual(leftPosition, ShelfPlacement.Resolve(leftPosition, Panel, leftWork, new Rectangle(0, 0, 1920, 38), 6));
    }

    [TestMethod]
    public void FarEdgesKeepThePanelReachable()
    {
        Assert.AreEqual(new Point(1550, 700), ShelfPlacement.Resolve(new Point(3100, 5000), Panel, Work, Rectangle.Empty, 6));
        Assert.AreEqual(Point.Empty, ShelfPlacement.Resolve(new Point(-32, -40), Panel, Work, Rectangle.Empty, 6));
    }

    [TestMethod]
    public void AnOversizedShelfLeavesItsHandleBelowTheBar()
    {
        var bounds = new Rectangle(0, 0, 830, 400);
        Assert.AreEqual(new Point(0, 44), ShelfPlacement.Resolve(Point.Empty, new Size(370, 470),
            bounds, new Rectangle(0, 0, 830, 38), 6));
    }
}
