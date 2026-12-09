using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockColdLaunchArtworkTests
{
    [TestMethod]
    public void SilhouetteFeathersTowardTheEdgeWithoutABrightOutline()
    {
        var image = DockColdLaunchArtwork.Create(40, 30, 18, 110, 180);
        Assert.HasCount(40 * 30 * 4, image);
        Assert.AreEqual((byte)0, image[3]);
        Assert.AreEqual((byte)105, image[(15 * 40 + 20) * 4 + 3]);
        Assert.IsGreaterThan((byte)0, image[20 * 4 + 3]);
        Assert.IsLessThan((byte)105, image[20 * 4 + 3]);
        for (var offset = 0; offset < image.Length; offset += 4)
        for (var channel = 0; channel < 3; channel++)
            Assert.IsLessThanOrEqualTo(image[offset + 3], image[offset + channel]);
    }

    [TestMethod]
    public void NoUnboundedOrEmptyArtworkAllocation()
    {
        Assert.IsEmpty(DockColdLaunchArtwork.Create(193, 1, 0, 0, 0));
        Assert.IsEmpty(DockColdLaunchArtwork.Create(1, 0, 0, 0, 0));
    }
}
