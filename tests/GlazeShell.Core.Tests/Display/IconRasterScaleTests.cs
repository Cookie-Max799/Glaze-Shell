using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class IconRasterScaleTests
{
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
