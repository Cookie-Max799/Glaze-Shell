using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class OverviewHeaderReservationTests
{
    [TestMethod]
    public void MeasuredHeaderDoesNotShrinkTheFirstLayout()
    {
        var initial = OverviewHeaderReservation.Grow(0, 30, 180, 8);
        Assert.AreEqual(188d, initial);
        Assert.AreEqual(initial, OverviewHeaderReservation.Grow(initial, 30, 79, 8));
        Assert.AreEqual(initial, OverviewHeaderReservation.Grow(initial, 30, null, 8));
    }

    [TestMethod]
    public void ExpandsForRealOverlapButIgnoresSubpixelLayoutNoise()
    {
        Assert.AreEqual(188d, OverviewHeaderReservation.Grow(188, 30, 181, 8));
        Assert.AreEqual(208d, OverviewHeaderReservation.Grow(188, 30, 200, 8));
    }
}
