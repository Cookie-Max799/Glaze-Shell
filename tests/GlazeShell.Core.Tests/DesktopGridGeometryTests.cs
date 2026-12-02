using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DesktopGridGeometryTests
{
    [TestMethod]
    public void SnapSeparatesCollidingTilesAndKeepsThemInBoundsAfterResize()
    {
        var wide = new DesktopGridGeometry(1400, 800, 4, 48, 8);
        var narrow = new DesktopGridGeometry(245, 205, 4, 68, 16);
        var saved = new Dictionary<string, DesktopGridPoint>
        {
            ["one"] = wide.At(wide.Columns * wide.Rows - 1),
            ["two"] = wide.At(wide.Columns * wide.Rows - 2),
            ["three"] = wide.At(wide.Columns * (wide.Rows - 1) - 1),
        };
        var layout = narrow.Arrange(["one", "two", "three", "new"], saved, auto: false, snap: true);

        Assert.AreEqual(1, narrow.Columns);
        Assert.AreEqual(4, layout.Values.Distinct().Count());
        foreach (var point in layout.Values)
        {
            Assert.AreEqual(narrow.Clamp(point), point);
            Assert.AreEqual(narrow.At(narrow.Cell(point)), point);
        }
        Assert.AreEqual(saved["one"], wide.Arrange(["one", "two", "three"], saved, auto: false, snap: true)["one"]);
    }

    [TestMethod]
    public void FreePlacementRetainsFractionalCoordinatesAndAutomaticPlacementUsesOrder()
    {
        var geometry = new DesktopGridGeometry(500, 350, 3, 48, 8);
        var free = new DesktopGridPoint(22.5, 43.75);
        var preferred = new Dictionary<string, DesktopGridPoint> { ["second"] = free };

        var manual = geometry.Arrange(["first", "second"], preferred, auto: false, snap: false);
        var automatic = geometry.Arrange(["first", "second"], preferred, auto: true, snap: true);

        Assert.AreEqual(free, manual["second"]);
        Assert.AreNotEqual(geometry.Cell(manual["first"]), geometry.Cell(free));
        Assert.AreEqual(geometry.At(0), automatic["first"]);
        Assert.AreEqual(geometry.At(1), automatic["second"]);
    }
}
