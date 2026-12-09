using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class IconRasterScaleTests
{
    [TestMethod]
    [DataRow(48, 1.0, 96)]
    [DataRow(48, 1.5, 96)]
    [DataRow(80, 1.25, 128)]
    [DataRow(80, 1.75, 192)]
    [DataRow(80, 2.5, 256)]
    [DataRow(80, 4.0, 256)]
    public void DesktopSourceAccountsForIconSizeAndDisplayScale(int dips, double scale, int expected)
    {
        Assert.AreEqual(expected, IconRasterScale.DesktopSourceEdge(dips, scale));
    }

    [TestMethod]
    public void SmallIconScalesSmoothlyWithoutAnOpaqueOrBrightFringe()
    {
        byte[] source = [0, 0, 0, 0, 0, 0, 180, 180, 0, 0, 180, 180, 0, 0, 0, 0];
        var frame = IconRasterScale.Enlarge(source, 4, 1, 96);
        Assert.AreEqual(8, frame.Width);
        Assert.AreEqual(2, frame.Height);
        Assert.AreEqual((byte)0, frame.Pixels[3]);
        Assert.IsTrue(frame.Pixels[7] is > 0 and < 180);
        for (var i = 0; i < frame.Pixels.Length; i += 4)
            Assert.AreEqual(frame.Pixels[i + 3], frame.Pixels[i + 2]);
    }

    [TestMethod]
    public void DoesNotResampleNativeHighResolutionArtwork()
    {
        var source = new byte[128 * 128 * 4];
        var frame = IconRasterScale.Enlarge(source, 128, 128, 256);
        Assert.AreSame(source, frame.Pixels);
    }
}
