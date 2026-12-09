using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class WindowGenieMotionTests
{
    [TestMethod]
    public void StartsAsTheWindowAndPullsInBottomWithConcaveSides()
    {
        const int stride = 150;
        var pixels = new byte[stride * 160 * 4];
        byte[] image = [30, 50, 70, 255];
        Assert.IsTrue(WindowGenieMotion.Render(pixels, stride, 160, new(10, 10, 110, 75),
            new(105, 150), image, 1, 1, 0));
        Assert.AreEqual(110, RowWidth(pixels, stride, 12));
        Assert.AreEqual(0, RowWidth(pixels, stride, 86));
        Assert.AreEqual((byte)70, pixels[(12 * stride + 10) * 4 + 2]);
        Assert.AreEqual(byte.MaxValue, pixels[(12 * stride + 10) * 4 + 3]);
        Assert.IsTrue(WindowGenieMotion.Render(pixels, stride, 160, new(10, 10, 110, 75),
            new(105, 150), image, 1, 1, .45));
        var active = Enumerable.Range(0, 160).Where(y => RowWidth(pixels, stride, y) > 0).ToArray();
        var top = RowWidth(pixels, stride, active[2]);
        var middle = RowWidth(pixels, stride, active[active.Length / 2]);
        var bottom = RowWidth(pixels, stride, active[^2]);
        Assert.IsGreaterThan(108, active[^1]);
        Assert.IsLessThanOrEqualTo(12, active[0]);
        Assert.IsGreaterThan(85, top);
        Assert.IsLessThan(16, bottom);
        Assert.IsGreaterThan(middle, top);
        Assert.IsGreaterThan(bottom, middle);
        Assert.IsLessThan((top + bottom) * .5 - 12, (double)middle);
    }

    [TestMethod]
    public void EarlyPinchKeepsTheUpperEdgeAnchoredThenTheUpperEdgeAccelerates()
    {
        const int stride = 150;
        var pixels = new byte[stride * 160 * 4];
        byte[] image = [30, 50, 70, 255];
        var origin = new System.Drawing.RectangleF(10, 10, 110, 75);
        var dock = new System.Drawing.PointF(105, 150);
        Assert.IsTrue(WindowGenieMotion.Render(pixels, stride, 160, origin, dock, image, 1, 1, .24));
        Assert.AreEqual(0, RowWidth(pixels, stride, 9));
        Assert.IsGreaterThan(100, RowWidth(pixels, stride, 10));
        var bottomAtPinch = Enumerable.Range(0, 160).Last(y => RowWidth(pixels, stride, y) > 0);
        Assert.IsLessThan(60, RowWidth(pixels, stride, bottomAtPinch - 2));

        Assert.IsTrue(WindowGenieMotion.Render(pixels, stride, 160, origin, dock, image, 1, 1, .64));
        var upperMidway = Enumerable.Range(0, 160).First(y => RowWidth(pixels, stride, y) > 0);
        Assert.IsTrue(WindowGenieMotion.Render(pixels, stride, 160, origin, dock, image, 1, 1, .84));
        var upperLate = Enumerable.Range(0, 160).First(y => RowWidth(pixels, stride, y) > 0);
        Assert.IsGreaterThan(upperMidway - 10, upperLate - upperMidway);
    }

    [TestMethod]
    public void EndClearsTheWholeBufferForEitherPlaybackDirection()
    {
        var pixels = Enumerable.Repeat((byte)255, 32 * 32 * 4).ToArray();
        Assert.IsFalse(WindowGenieMotion.Render(pixels, 32, 32, new(2, 2, 20, 20),
            new(26, 30), [30, 50, 70, 255], 1, 1, 1));
        Assert.IsFalse(pixels.AsSpan().ContainsAnyExcept((byte)0));
    }

    [TestMethod]
    public void CroppedFrameWithScreenOffsetAndPaddedStrideMatchesTheFullFrame()
    {
        var window = new RectangleF(-680, -120, 600, 116);
        var dock = new PointF(10, -8);
        byte[] image = [0, 0, 0, 255, 0, 60, 200, 255, 30, 40, 50, 255, 0, 100, 0, 255];
        const double progress = .75;
        var frame = new WindowGenieMotion.Frame(window, dock, progress);
        var visible = frame.Bounds;
        Assert.IsGreaterThan(dock.X + 1, (float)visible.Right);
        var full = new Rectangle(-700, -130, 760, 150);
        var fullPixels = new byte[full.Width * full.Height * 4];
        var stride = visible.Width + 13;
        var croppedPixels = new byte[stride * visible.Height * 4];
        Array.Fill(croppedPixels, (byte)99);
        Assert.IsTrue(frame.RenderTo(fullPixels, full.Width, full, image, 2, 2));
        Assert.IsTrue(frame.RenderTo(croppedPixels, stride, visible, image, 2, 2));

        for (var y = 0; y < visible.Height; y++)
        {
            var expectedOffset = ((visible.Y - full.Y + y) * full.Width + visible.X - full.X) * 4;
            var actual = croppedPixels.AsSpan(y * stride * 4, visible.Width * 4);
            Assert.IsTrue(actual.SequenceEqual(fullPixels.AsSpan(expectedOffset, actual.Length)));
            Assert.IsFalse(croppedPixels.AsSpan(y * stride * 4 + actual.Length, 13 * 4).ContainsAnyExcept((byte)99));
        }
    }

    [TestMethod]
    public void MovingCornersAreRoundedAndSlopingEdgesHavePartialCoverage()
    {
        var window = new RectangleF(20, 15, 320, 150);
        var frame = new WindowGenieMotion.Frame(window, new PointF(430, 250), .24);
        var visible = frame.Bounds;
        var pixels = new byte[visible.Width * visible.Height * 4];
        Assert.IsTrue(frame.RenderTo(pixels, visible.Width, visible, [50, 60, 70, 255], 1, 1));

        var firstCovered = Enumerable.Range(0, visible.Width).First(x => pixels[x * 4 + 3] != 0);
        Assert.IsGreaterThan(window.Left + 1, (float)(visible.Left + firstCovered));
        Assert.IsLessThan(byte.MaxValue, pixels[firstCovered * 4 + 3]);
        Assert.AreEqual(byte.MaxValue, pixels[(180 - visible.Left) * 4 + 3]);
    }

    [TestMethod]
    public void OpaqueScanlineMatchesSinglePixelSampling()
    {
        var viewport = new Rectangle(0, 0, 128, 1);
        var frame = new WindowGenieMotion.Frame(viewport, PointF.Empty, 0);
        byte[] image = [0, 10, 20, 255, 25, 30, 40, 255, 60, 70, 80, 255, 90, 100, 120, 255];
        var scanline = new byte[viewport.Width * 4];
        Span<byte> pixel = stackalloc byte[4];
        Assert.IsTrue(frame.RenderTo(scanline, viewport.Width, viewport, image, 4, 1));
        for (var x = 0; x < viewport.Width; x++)
        {
            Assert.IsTrue(frame.RenderTo(pixel, 1, new Rectangle(x, 0, 1, 1), image, 4, 1));
            Assert.IsTrue(pixel.SequenceEqual(scanline.AsSpan(x * 4, 4)));
        }
    }

    private static int RowWidth(byte[] pixels, int stride, int y) =>
        Enumerable.Range(0, stride).Count(x => pixels[(y * stride + x) * 4 + 3] > 4);
}
