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
    public void BottomRowUsesSpaceOnBothSidesOfDock()
    {
        var geometry = new DesktopGridGeometry(650, 400, 4, 48, 8, 205, 325, 240, 75);
        var left = geometry.At(2 * geometry.Columns);
        var right = geometry.At(3 * geometry.Columns - 1);
        var saved = new Dictionary<string, DesktopGridPoint>
        {
            ["left"] = left,
            ["right"] = right,
            ["center"] = new(270, left.Y),
        };

        foreach (var snap in new[] { true, false })
        {
            var layout = geometry.Arrange(["left", "right", "center", "new"], saved, auto: false, snap: snap);
            Assert.AreEqual(400 - geometry.TileHeight, left.Y);
            Assert.AreEqual(left, layout["left"]);
            Assert.AreEqual(right, layout["right"]);
            Assert.IsFalse(layout.Values.Any(geometry.OverlapsExclusion));
        }
    }

    [TestMethod]
    public void SmallIconsFitMoreColumnsAndRows()
    {
        var small = new DesktopGridGeometry(650, 400, 0, 32, 8);
        var medium = new DesktopGridGeometry(650, 400, 0, 48, 8);

        Assert.IsGreaterThan(medium.Columns, small.Columns);
        Assert.IsGreaterThan(medium.Rows, small.Rows);
    }

    [TestMethod]
    public void SmallIconColumnsUseTheEntireAvailableWidth()
    {
        var geometry = new DesktopGridGeometry(650, 400, 0, DesktopGridPreferences.SmallIconSize, 8);

        Assert.AreEqual(9, geometry.Columns);
        Assert.AreEqual(650, geometry.At(geometry.Columns - 1).X + geometry.TileWidth, 0.000001);
        for (var column = 0; column < geometry.Columns; column++)
            Assert.AreEqual(column, geometry.Cell(geometry.At(column)));
    }

    [TestMethod]
    public void FreeLayoutSeparatesTilesAcrossCellBoundariesAndAddsSpaceWhenFull()
    {
        var geometry = new DesktopGridGeometry(216, 205, 4, 48, 8);
        var free = new DesktopGridPoint(54.5, 50.5);
        var saved = new Dictionary<string, DesktopGridPoint>
        {
            ["first"] = free,
            ["second"] = geometry.At(0),
        };

        var layout = geometry.Arrange(["first", "second", "third", "fourth"], saved, auto: false, snap: false);

        Assert.AreEqual(free, layout["first"]);
        Assert.IsGreaterThan(205, geometry.Height);
        foreach (var (key, point) in layout)
        {
            Assert.AreEqual(point, geometry.Clamp(point));
            Assert.IsTrue(geometry.CanPlace(point, layout.Where(pair => pair.Key != key).Select(pair => pair.Value)));
        }
    }

    [TestMethod]
    public void FreeDragKeepsPreciseCoordinatesAndFitsBesideAnotherSmallIcon()
    {
        var geometry = new DesktopGridGeometry(500, 300, 2, 36, 4);
        DesktopGridPoint[] moving = [new(0, 0)];
        DesktopGridPoint[] occupied = [new(100, 50)];
        var free = new DesktopGridPoint(42.5, 52.75);
        var edge = new DesktopGridPoint(44, 52.75);

        Assert.AreEqual(free, geometry.FindFreeOffset(free, moving, occupied));
        Assert.AreEqual(edge, geometry.FindFreeOffset(new(45, 52.75), moving, occupied));
        Assert.IsTrue(geometry.CanPlace(edge, occupied));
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
