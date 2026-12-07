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
