using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockIndicatorLayoutTests
{
    [TestMethod]
    public void ClosedTileHasNoIndicatorAndSingleWindowKeepsOriginalLine()
    {
        Assert.AreEqual(default(DockIndicatorLayout), DockIndicatorLayout.Resolve(0, 34));
        Assert.AreEqual(new DockIndicatorLayout(1, 12, 0, 0), DockIndicatorLayout.Resolve(1, 34));
    }

    [TestMethod]
    [DataRow(2, 34d)]
    [DataRow(3, 34d)]
    [DataRow(5, 34d)]
    [DataRow(8, 34d)]
    [DataRow(3, 22d)]
    public void MultipleWindowsGetOneDistinctSegmentEachWithinTheTile(int windows, double size)
    {
        var layout = DockIndicatorLayout.Resolve(windows, size);
        Assert.AreEqual(windows, layout.Segments);
        Assert.AreEqual(0, layout.NumericCount);
        Assert.IsGreaterThanOrEqualTo(1.75, layout.SegmentWidth);
        Assert.IsGreaterThanOrEqualTo(1.75, layout.Gap);
        Assert.IsLessThanOrEqualTo(size - 5 + 0.000001,
            layout.Segments * layout.SegmentWidth + (layout.Segments - 1) * layout.Gap);
    }

    [TestMethod]
    public void CountIsNotTruncatedWhenSegmentsWouldBeUnclear()
    {
        var layout = DockIndicatorLayout.Resolve(12, 34);
        Assert.AreEqual(12, layout.NumericCount);
        Assert.AreEqual(0, layout.Segments);
    }
}
