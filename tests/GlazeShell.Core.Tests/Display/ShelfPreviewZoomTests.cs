using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfPreviewZoomTests
{
    private static readonly Rectangle Viewport = new(0, 0, 400, 200);

    [TestMethod]
    public void FitKeepsTheEntireSourceAndItsAspectRatio()
    {
        var fitted = new Rectangle(70, 0, 260, 200);
        Assert.AreEqual(fitted, ShelfPreviewZoom.Fit.Apply(fitted, Viewport));
    }

    [TestMethod]
    public void ZoomKeepsTheChosenLeftEdgeUnderThePointer()
    {
        var zoom = ShelfPreviewZoom.Fit.ZoomBy(ShelfPreviewZoom.WheelFactor(120), 0, 0.5);
        Assert.AreEqual(new Rectangle(0, -25, 500, 250), zoom.Apply(Viewport, Viewport));
        Assert.AreEqual(ShelfPreviewZoom.Fit, zoom.ZoomBy(ShelfPreviewZoom.WheelFactor(-120), 0, 0.5));
    }

    [TestMethod]
    public void SmallWheelDeltasComposeToOneDetent()
    {
        var zoom = ShelfPreviewZoom.Fit;
        for (var i = 0; i < 6; i++)
            zoom = zoom.ZoomBy(ShelfPreviewZoom.WheelFactor(20), 0.5, 0.5);
        Assert.AreEqual(1.25, zoom.Scale, 1e-10);
    }

    [TestMethod]
    public void AContinuousPinchPreservesItsAnchorAndDoesNotZoomPastLimits()
    {
        var zoom = ShelfPreviewZoom.Fit.ZoomBy(1.04, 0.25, 0.75);
        zoom = zoom.ZoomBy(1.07, 0.25, 0.75);
        Assert.AreEqual(1.04 * 1.07, zoom.Scale, 1e-10);
        Assert.AreEqual((1 - zoom.Scale) * -0.25, zoom.OffsetX, 1e-10);
        Assert.AreEqual((1 - zoom.Scale) * 0.25, zoom.OffsetY, 1e-10);
        Assert.AreEqual(4d, zoom.ZoomBy(20, 0.5, 0.5).Scale);
        Assert.AreEqual(ShelfPreviewZoom.Fit, zoom.ZoomBy(0.01, 0.5, 0.5));
        Assert.AreEqual(zoom, zoom.ZoomBy(double.NaN, 0.5, 0.5));
    }

    [TestMethod]
    public void PanningCannotExposeBlankBeyondTheImage()
    {
        var zoom = new ShelfPreviewZoom(2, 0, 0).Pan(1, -2);
        var bounds = zoom.Apply(Viewport, Viewport);
        Assert.AreEqual(new Rectangle(0, -200, 800, 400), bounds);
        Assert.IsTrue(bounds.Contains(Viewport));
    }
}
