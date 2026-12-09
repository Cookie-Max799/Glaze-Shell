using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockArtworkMipMapTests
{
    [TestMethod]
    public void PrefilterPreservesTransparentEdgesAndThinDetails()
    {
        var pixels = new byte[16 * 16 * 4];
        pixels[0] = 128;
        pixels[3] = 255;

        var reduced = new DockArtworkMipMap(16, 16, pixels).SelectLevel(8, 8);

        Assert.AreEqual(8, reduced.Width);
        Assert.AreEqual((byte)32, reduced.Pixels[0]);
        Assert.AreEqual((byte)64, reduced.Pixels[3]);
        Assert.AreEqual((byte)0, reduced.Pixels[7]);
    }

    [TestMethod]
    public void IncreasingIconSizeNeverReusesAnUndersizedMipLevel()
    {
        var image = new DockArtworkMipMap(128, 128, new byte[128 * 128 * 4]);

        Assert.AreEqual(32, image.SelectLevel(30, 30).Width);
        Assert.AreEqual(64, image.SelectLevel(52, 52).Width);
        Assert.AreEqual(128, image.SelectLevel(65, 65).Width);
    }

    [TestMethod]
    public void OddDimensionsKeepTheFinalColoredPixel()
    {
        var pixels = new byte[17 * 17 * 4];
        pixels[^1] = 255;
        var reduced = new DockArtworkMipMap(17, 17, pixels).SelectLevel(9, 9);
        Assert.AreEqual(9, reduced.Height);
        Assert.AreEqual((byte)255, reduced.Pixels[^1]);
    }

    [TestMethod]
    public void MagnificationChangesMipContinuouslyAcrossTheSameBoundaryInBothDirections()
    {
        var image = new DockArtworkMipMap(128, 128, new byte[128 * 128 * 4]);
        var atRest = image.SelectFilter(32, 32);
        var justBelow64 = image.SelectFilter(63.99, 63.99);
        var justAbove64 = image.SelectFilter(64.01, 64.01);

        Assert.AreEqual(32, atRest.Fine.Width);
        Assert.AreEqual(0, atRest.CoarseWeight, 0.00001);
        Assert.AreEqual(64, justBelow64.Fine.Width);
        Assert.IsLessThan(0.001, justBelow64.CoarseWeight);
        Assert.AreEqual(64, justAbove64.Coarse.Width);
        Assert.IsGreaterThan(0.999, justAbove64.CoarseWeight);
        Assert.AreSame(justBelow64.Fine.Pixels, justAbove64.Coarse.Pixels);
    }
}