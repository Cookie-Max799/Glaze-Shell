using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class RoundedThumbnailMaskTests
{
    [TestMethod]
    public void MaskContainsRealSubpixelCoverageAndLeavesLiveInteriorUntouched()
    {
        var bounds = new PixelRect(40, 50, 80, 60);
        var pixels = new byte[80 * 60 * 4];
        RoundedThumbnailMask.Paint(bounds, [bounds], 12, 0xD08040, pixels);
        var alphas = pixels.Where((_, i) => i % 4 == 3).ToArray();

        Assert.AreEqual(255, alphas[0]);
        Assert.AreEqual(0, alphas[30 * 80 + 40]);
        Assert.IsTrue(alphas.Contains((byte)64) || alphas.Any(alpha => alpha is > 0 and < 255));
        Assert.AreEqual(alphas[1 * 80 + 2], alphas[58 * 80 + 77]);
        Assert.IsTrue(pixels.Where((_, i) => i % 4 != 3).All(value => value <= 0xD0));
    }

    [TestMethod]
    [DataRow(12)]
    [DataRow(64)]
    [DataRow(65)]
    public void ArcMatchesOriginalEightByEightSampling(int radius)
    {
        var bounds = new PixelRect(14, 21, 136, 136);
        var pixels = new byte[bounds.Width * bounds.Height * 4];
        RoundedThumbnailMask.Paint(bounds, [bounds], radius, 0x7f5ea2, pixels);
        var repeated = new byte[pixels.Length];
        RoundedThumbnailMask.Paint(bounds, [bounds], radius, 0x7f5ea2, repeated);
        CollectionAssert.AreEqual(pixels, repeated);
        for (var y = 0; y < radius; y++)
        for (var x = 0; x < radius; x++)
        {
            var outside = 0;
            for (var sy = 0; sy < 8; sy++)
            for (var sx = 0; sx < 8; sx++)
            {
                var dx = radius - x - (sx + 0.5) / 8;
                var dy = radius - y - (sy + 0.5) / 8;
                if (dx * dx + dy * dy > radius * radius) outside++;
            }
            Assert.AreEqual((byte)((outside * 255 + 32) / 64), pixels[(y * bounds.Width + x) * 4 + 3]);
        }
    }

    [TestMethod]
    public void OcclusionAndZeroRadiusDoNotPaintOverOtherSurfaces()
    {
        var bounds = new PixelRect(20, 30, 50, 40);
        var pixels = new byte[50 * 40 * 4];
        RoundedThumbnailMask.Paint(bounds, [new(45, 30, 25, 40)], 10, 0xFFFFFF, pixels);

        Assert.AreEqual(0, pixels[3]);
        Assert.AreEqual(255, pixels[(50 - 1) * 4 + 3]);
        RoundedThumbnailMask.Paint(bounds, [bounds], 0, 0xFFFFFF, pixels);
        Assert.IsTrue(pixels.All(value => value == 0));
    }
}
