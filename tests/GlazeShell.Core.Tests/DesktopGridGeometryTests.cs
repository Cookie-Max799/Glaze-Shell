using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DesktopGridGeometryTests
{
    [TestMethod]
    public void SnapSeparatesCollidingTilesAndKeepsThemInBoundsAfterResize()
    {
        var wide = new DesktopGridGeometry(1400, 800, 4, 48, 8);
        var narrow = new DesktopGridGeometry(221, 205, 4, 68, 16);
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
        var bottomRow = (geometry.Rows - 1) * geometry.Columns;
        var left = geometry.At(bottomRow);
        var right = geometry.At(bottomRow + geometry.Columns - 1);
        var saved = new Dictionary<string, DesktopGridPoint>
        {
            ["left"] = left,
            ["right"] = right,
            ["center"] = new(270, left.Y),
        };

        foreach (var snap in new[] { true, false })
        {
            var layout = geometry.Arrange(["left", "right", "center", "new"], saved, auto: false, snap: snap);
            Assert.AreEqual(400, left.Y + geometry.TileHeight, 0.000001);
            Assert.IsLessThanOrEqualTo(400, left.Y + geometry.TileHeight);
            Assert.AreEqual(left, layout["left"]);
            Assert.AreEqual(right, layout["right"]);
            Assert.IsFalse(layout.Values.Any(geometry.OverlapsExclusion));
        }
    }

    [TestMethod]
    public void BottomAlignmentKeepsSavedSlotsAndOverflowRowsSeparated()
    {
        const int width = 650;
        const int height = 472;
        var regular = new DesktopGridGeometry(width, height, 0, 48, 8);
        var aligned = new DesktopGridGeometry(width, height, 64, 48, 8, 205, 402, 240, 70);
        var lastVisibleCell = (regular.Rows - 1) * aligned.Columns;
        var old = regular.At(lastVisibleCell);
        var bottom = aligned.At(lastVisibleCell);
        var overflow = aligned.At(lastVisibleCell + aligned.Columns);

        Assert.AreEqual(height, bottom.Y + aligned.TileHeight, 0.000001);
        Assert.IsGreaterThan(old.Y, bottom.Y);
        Assert.AreEqual(bottom.Y + aligned.StepY, overflow.Y, 0.000001);
        var savedUnaligned = new DesktopGridPlacement("old", old.X, old.Y, UniformSpacing: true);
        Assert.AreEqual(bottom, aligned.ImportPlacement(savedUnaligned, true, height, 48, 8));
        Assert.AreEqual(lastVisibleCell, aligned.Cell(bottom));
        Assert.AreEqual(lastVisibleCell + aligned.Columns, aligned.Cell(overflow));

        DesktopGridPoint[] moving = [new(0, 0)];
        Assert.AreEqual(bottom, aligned.FindFreeOffset(bottom, moving, []));
        var dockCenter = bottom with { X = 270 };
        Assert.IsTrue(aligned.OverlapsExclusion(dockCenter));
        var nearest = aligned.FindFreeOffset(dockCenter, moving, []);
        Assert.IsNotNull(nearest);
        Assert.IsFalse(aligned.OverlapsExclusion(nearest.Value));
    }

    [TestMethod]
    public void SmallIconsFitMoreColumnsAndRows()
    {
        var small = new DesktopGridGeometry(650, 425, 0, 32, 8);
        var medium = new DesktopGridGeometry(650, 425, 0, 48, 8);

        Assert.IsGreaterThan(medium.Columns, small.Columns);
        Assert.IsGreaterThan(medium.Rows, small.Rows);
    }

    [TestMethod]
    [DataRow(36, 4)]
    [DataRow(48, 4)]
    [DataRow(48, 8)]
    [DataRow(68, 16)]
    public void AllVerticalGapsAreUniformAndBottomRowUsesSpaceBesideDock(int iconSize, int spacing)
    {
        var geometry = new DesktopGridGeometry(651, 415, 0, iconSize, spacing, 205, 310, 240, 105);
        var withoutDock = new DesktopGridGeometry(689, 443, 0, iconSize, spacing);

        Assert.AreEqual(spacing, geometry.StepX - geometry.TileWidth, 0.000001);
        Assert.IsGreaterThanOrEqualTo(spacing - 0.000001, geometry.StepY - geometry.TileHeight);
        Assert.AreEqual(withoutDock.StepX, geometry.StepX);
        Assert.IsGreaterThanOrEqualTo(withoutDock.StepY, geometry.StepY);
        Assert.IsLessThanOrEqualTo(651, geometry.At(geometry.Columns - 1).X + geometry.TileWidth);
        for (var row = 0; row < geometry.Rows; row++)
        for (var column = 0; column < geometry.Columns; column++)
        {
            var cell = row * geometry.Columns + column;
            var point = geometry.At(cell);
            Assert.AreEqual(column * geometry.StepX, point.X, 0.000001);
            var expectedY = row * geometry.StepY;
            Assert.AreEqual(expectedY, point.Y, 0.000001);
            Assert.AreEqual(cell, geometry.Cell(point));
        }
        Assert.AreEqual(415, geometry.At((geometry.Rows - 1) * geometry.Columns).Y + geometry.TileHeight, 0.000001);
    }

    [TestMethod]
    public void SavedLegacySpacedRowsKeepTheirSlotsWithAndWithoutDock()
    {
        var grid = new DesktopGridGeometry(1000, 407, 3, 48, 4, 276, 340, 480, 67);
        var oldTop = new DesktopGridPlacement("top", 400, 106);
        var oldBottom = new DesktopGridPlacement("bottom", 800, 305);
        var oldWithoutDock = oldBottom with { Y = 212 };
        var withoutDock = new DesktopGridGeometry(1000, 407, 3, 48, 4);

        Assert.AreEqual(grid.At(grid.Columns + 4), grid.ImportPlacement(oldTop, true, 407, 48, 4));
        Assert.AreEqual(grid.At(2 * grid.Columns + 8), grid.ImportPlacement(oldBottom, true, 407, 48, 4));
        Assert.AreEqual(withoutDock.At(2 * withoutDock.Columns + 8), withoutDock.ImportPlacement(oldWithoutDock, true, 407, 48, 4));
        Assert.AreEqual(new DesktopGridPoint(800, 305), grid.ImportPlacement(oldBottom, false, 407, 48, 4));
        var originalCell = grid.Columns + 4;
        var savedCell = grid.SavePlacement("explicit", grid.At(originalCell), snap: true);
        Assert.AreEqual(grid.At(originalCell), grid.ImportPlacement(savedCell, true, 407, 48, 4));
        Assert.AreEqual(withoutDock.At(withoutDock.Columns + 4), withoutDock.ImportPlacement(savedCell, true, 407, 48, 4));
    }

    [TestMethod]
    public void OccupiedCellReservesClosestPhysicalGapInsteadOfJumpingARow()
    {
        var geometry = new DesktopGridGeometry(650, 400, 4, 48, 8);
        var cell = geometry.Columns + 2;
        var wanted = geometry.At(cell);
        var used = new HashSet<int> { cell };

        var available = geometry.Reserve(wanted, used);
        Assert.AreEqual(wanted.Y, available.Y);
        Assert.AreEqual(geometry.StepX, Math.Abs(available.X - wanted.X), 0.000001);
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
        var edge = new DesktopGridPoint(48, 52.75);

        Assert.AreEqual(free, geometry.FindFreeOffset(free, moving, occupied));
        Assert.AreEqual(edge, geometry.FindFreeOffset(new(49, 52.75), moving, occupied));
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
