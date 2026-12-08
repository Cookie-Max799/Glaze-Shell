using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockMinimizeMotionTests
{
    [TestMethod]
    public void StartsAtExactWindowBoundsAndFinishesAtDock()
    {
        Assert.AreEqual((-1220, -30, 1200, 800), DockMinimizeMotion.BoundsAt(-1220, -30, 1200, 800, -500.5, 1019.5, 0));
        Assert.AreEqual((-501, 1019, 1, 1), DockMinimizeMotion.BoundsAt(-1220, -30, 1200, 800, -500.5, 1019.5, 1));
    }

    [TestMethod]
    public void DoesNotStretchPixelsAndNeverReverses()
    {
        var previous = 900;
        var previousOpacity = 1.0;
        for (var frame = 0; frame <= 60; frame++)
        {
            var time = frame / 60.0;
            var bounds = DockMinimizeMotion.BoundsAt(20, 20, 600, 900, 600, 1080, time);
            var opacity = DockMinimizeMotion.OpacityAt(time);
            Assert.IsLessThanOrEqualTo(previous, bounds.Height);
            Assert.IsLessThanOrEqualTo(previousOpacity, opacity);
            if (bounds.Height >= 10)
                Assert.IsLessThanOrEqualTo(1, Math.Abs(bounds.Width - bounds.Height * (2.0 / 3)));
            previous = bounds.Height;
            previousOpacity = opacity;
        }
        Assert.AreEqual(0, previousOpacity);
    }
}
