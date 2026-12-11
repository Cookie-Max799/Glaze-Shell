using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfPreviewSizeTests
{
    [TestMethod]
    public void NormalDragAndResetKeepIndependentDimensions()
    {
        Assert.AreEqual(new ShelfPreviewSize(510, 325), ShelfPreviewSize.Clamp(510, 325, 1280, 900));
        Assert.AreEqual(new ShelfPreviewSize(370, 212), ShelfPreviewSize.Default);
    }

    [TestMethod]
    public void PreviewCannotShrinkPastTheUsableMinimum()
    {
        Assert.AreEqual(new ShelfPreviewSize(240, 128), ShelfPreviewSize.Clamp(18, -95, 1280, 900));
    }

    [TestMethod]
    public void SmallMonitorWinsOverPreviewMinimumAndMaximum()
    {
        Assert.AreEqual(new ShelfPreviewSize(185, 90), ShelfPreviewSize.Clamp(870, 580, 185, 90));
        Assert.AreEqual(new ShelfPreviewSize(880, 610), ShelfPreviewSize.Clamp(3000, 3000, 3000, 3000));
    }

    [TestMethod]
    public void WebResizeHasTheSameInsetOnEverySide()
    {
        const int inset = 26;
        var size = ShelfPreviewSize.FitWebCorner(490, 262, 370, 194, inset, 1280, 900);
        Assert.AreEqual(490, size.Width);
        var height = ShelfPreviewSize.WebHeight(size.Width - inset);
        Assert.AreEqual(16d / 9, (size.Width - inset) / height, 0.0001);
        Assert.AreEqual(261d, height, 0.0001);
    }

    [TestMethod]
    public void VerticalDragAlsoChangesTheWidthOfTheWebFrame()
    {
        var size = ShelfPreviewSize.FitWebCorner(370, 262, 370, 194, 26, 1280, 900);
        Assert.AreEqual(new ShelfPreviewSize(399, 210), size);
    }

    [TestMethod]
    public void OpposingDiagonalAxesDoNotSnapBetweenTwoSizes()
    {
        var samples = Enumerable.Range(289, 12).Select(y =>
            ShelfPreviewSize.FitWebCorner(194, y, 370, 194, 26, 1280, 900).Width).ToArray();
        Assert.IsTrue(samples.Zip(samples.Skip(1)).All(pair => pair.Second - pair.First is >= 0 and <= 3));
        Assert.IsLessThan(samples[^1], samples[0]);
    }

    [TestMethod]
    public void DraggingDownCannotShrinkTheWindowWhenHorizontalOffsetStaysConstant()
    {
        var widths = Enumerable.Range(194, 151).Select(y =>
            ShelfPreviewSize.FitWebCorner(490, y, 370, 194, 26, 1280, 900).Width).ToArray();
        Assert.IsTrue(widths.Zip(widths.Skip(1)).All(pair => pair.Second - pair.First is >= 0 and <= 1));
    }

    [TestMethod]
    public void WebFrameStaysWithinTheAvailablePreviewHeight()
    {
        const int inset = 26;
        var size = ShelfPreviewSize.FitWebCorner(1500, 258, 370, 194, inset, 900, 118);
        Assert.IsLessThanOrEqualTo(118d, ShelfPreviewSize.WebHeight(size.Width - inset));
    }
}
