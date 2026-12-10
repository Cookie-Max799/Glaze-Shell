using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class PopupHeightMotionTests
{
    [TestMethod]
    public void ShortContentStaysCompactAndOverflowFitsTheMonitor()
    {
        Assert.AreEqual(254d, PopupHeightMotion.Fit(254, 680));
        Assert.AreEqual(680d, PopupHeightMotion.Fit(1400, 680));
        Assert.AreEqual(1d, PopupHeightMotion.Fit(600, -2));
    }

    [TestMethod]
    public void ExpandingAndContractingAreMonotonicAndFinishAtTheExactHeight()
    {
        const double duration = PopupHeightMotion.DurationMilliseconds;
        Assert.AreEqual(180d, PopupHeightMotion.Interpolate(180, 400, 0));
        Assert.AreEqual(400d, PopupHeightMotion.Interpolate(180, 400, duration));
        Assert.AreEqual(180d, PopupHeightMotion.Interpolate(400, 180, duration + 2));
        var lastHeight = 400d;
        for (var t = 0; t <= (int)duration; t++)
        {
            var height = PopupHeightMotion.Interpolate(400, 180, t);
            Assert.IsLessThanOrEqualTo(lastHeight, height);
            lastHeight = height;
        }
    }

    [TestMethod]
    public void ReversingStartsFromTheDisplayedHeightWithoutJumping()
    {
        var visible = PopupHeightMotion.Interpolate(200, 400, 65);
        Assert.AreEqual(visible, PopupHeightMotion.Interpolate(visible, 200, 0));
        Assert.IsLessThan(visible, PopupHeightMotion.Interpolate(visible, 200, 70));
    }
}
