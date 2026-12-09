using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DesktopMenuPlacementTests
{
    [TestMethod]
    public void TallMenuScrollsBetweenReservedTopAndDock()
    {
        var p = DesktopMenuPlacement.Place(1000, 700, 50, new(310, 620, 400, 80), 500, 685, 300, 800);
        Assert.AreEqual(62d, p.Y);
        Assert.AreEqual(546d, p.MaximumHeight);
        Assert.AreEqual(p.MaximumHeight, p.Height);
    }

    [TestMethod]
    public void MenuBesideDockCanUseBottomEdgeAndClampsRight()
    {
        var p = DesktopMenuPlacement.Place(1200, 800, 50, new(400, 730, 360, 70), 1190, 799, 210, 170);
        Assert.AreEqual(978d, p.X);
        Assert.AreEqual(788d, p.Y + p.Height);
    }

    [TestMethod]
    public void SmallDisplayPlacesMenuBesideDockWhenHeightWouldOtherwiseBeUnusable()
    {
        var p = DesktopMenuPlacement.Place(1200, 400, 80, new(450, 160, 300, 240), 520, 208, 260, 280);
        Assert.IsTrue(p.X + p.Width <= 438 || p.X >= 762);
        Assert.IsGreaterThan(270, p.MaximumHeight);
    }
}
