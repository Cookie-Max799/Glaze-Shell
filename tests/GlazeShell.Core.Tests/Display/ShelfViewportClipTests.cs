using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfViewportClipTests
{
    [TestMethod]
    public void FittedPageKeepsAllPixelsAndScreenCornerRadius()
    {
        var clip = ShelfViewportClip.Resolve(1280, 720, 320, 220, .25, 0, 20, 16);
        Assert.AreEqual(new ShelfViewportClip(0, 0, 1280, 720, 64), clip);
    }

    [TestMethod]
    public void ZoomedPageRoundsVisibleViewportRatherThanOriginalSource()
    {
        var clip = ShelfViewportClip.Resolve(1280, 720, 320, 200, .5, -160, -80, 16);
        Assert.AreEqual(new ShelfViewportClip(320, 160, 640, 400, 32), clip);
    }

    [TestMethod]
    public void CornerRadiusShrinksWhenVisibleStripIsVeryNarrow()
    {
        var clip = ShelfViewportClip.Resolve(1280, 720, 320, 200, .5, 314, 0, 16);
        Assert.AreEqual(new ShelfViewportClip(0, 0, 12, 400, 6), clip);
    }
}
