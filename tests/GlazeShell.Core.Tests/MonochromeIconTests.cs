using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class MonochromeIconTests
{
    [TestMethod]
    public void DockMonochromeKeepsAlphaAndShading()
    {
        byte[] source = [0, 0, 0, 0, 20, 20, 20, 255, 180, 180, 180, 255, 32, 24, 16, 64];
        foreach (var ink in new byte[] { 24, 233 })
        {
            var result = MonochromeIcon.KeepRelief(source, ink, ink, ink);
            for (var i = 0; i < result.Length; i += 4)
            {
                Assert.AreEqual(source[i + 3], result[i + 3]);
                Assert.AreEqual(result[i], result[i + 1]);
                Assert.AreEqual(result[i], result[i + 2]);
                Assert.IsLessThanOrEqualTo(result[i + 3], result[i]);
            }
            Assert.IsLessThan(result[8], result[4]);
        }
    }

    [TestMethod]
    public void UsesOneInkAndPreservesTransparentEdgesForSolidArtwork()
    {
        var result = MonochromeIcon.Tint([12, 35, 40, 255, 12, 35, 40, 127, 12, 35, 40, 0], 200, 190, 180);
        byte[] expected = [180, 190, 200, 255, 180, 190, 200, 127, 180, 190, 200, 0];
        CollectionAssert.AreEqual(expected, result);
    }

    [TestMethod]
    public void CompactIconAveragesCoverageRatherThanSkippingPixels()
    {
        byte[] source = [40, 40, 40, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var frame = MonochromeIcon.Compact(source, 2, 2, 1, 200, 180, 160);
        byte[] expected = [40, 45, 50, 64];
        Assert.AreEqual(1, frame.Width);
        Assert.AreEqual(1, frame.Height);
        CollectionAssert.AreEqual(expected, frame.Pixels);
    }

    [TestMethod]
    public void CompactIconRemovesDetectedFlatBackingButKeepsForeground()
    {
        var source = new byte[16 * 16 * 4];
        for (var y = 0; y < 16; y++)
        for (var x = 0; x < 16; x++)
        {
            var offset = (y * 16 + x) * 4;
            var shade = x is >= 4 and < 12 && y is >= 4 and < 12 ? (byte)30 : (byte)235;
            source[offset] = source[offset + 1] = source[offset + 2] = shade;
            source[offset + 3] = 255;
        }
        var result = MonochromeIcon.Compact(source, 16, 16, 8, 24, 28, 32);
        Assert.AreEqual((byte)0, result.Pixels[3]);
        Assert.AreEqual((byte)255, result.Pixels[(4 * result.Width + 4) * 4 + 3]);
    }

    [TestMethod]
    public void CompactIconPreservesPremultipliedInkAndMultitoneCutouts()
    {
        byte[] source = [25, 30, 70, 255, 240, 240, 240, 255, 30, 30, 30, 127];
        var result = MonochromeIcon.Compact(source, 3, 1, 3, 200, 180, 160);
        byte[] expected = [160, 180, 200, 255, 0, 0, 0, 0, 80, 90, 100, 127];
        CollectionAssert.AreEqual(expected, result.Pixels);
    }

    [TestMethod]
    public void BrightDetailsBecomeCutoutsRatherThanASecondColor()
    {
        var result = MonochromeIcon.Tint([25, 30, 70, 255, 240, 240, 240, 255], 36, 44, 58);
        byte[] expected = [58, 44, 36, 255, 58, 44, 36, 0];
        CollectionAssert.AreEqual(expected, result);
    }
}
