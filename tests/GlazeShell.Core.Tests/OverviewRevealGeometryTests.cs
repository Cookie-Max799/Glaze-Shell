using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class OverviewRevealGeometryTests
{
    [TestMethod]
    public void StartsAtTheSelectedCardAndEndsAtTheScreenEdges()
    {
        Assert.AreEqual((150, 100, 150, 100), OverviewRevealGeometry.GetCutout(900, 600, 150, 100, 0));
        Assert.AreEqual((0, 0, 900, 600), OverviewRevealGeometry.GetCutout(900, 600, 150, 100, 1));
    }

    [TestMethod]
    public void NeverCoversAnAreaThatWasAlreadyRevealed()
    {
        var previous = OverviewRevealGeometry.GetCutout(1920, 1080, 280, 770, 0);
        for (var frame = 1; frame <= 60; frame++)
        {
            var next = OverviewRevealGeometry.GetCutout(1920, 1080, 280, 770, frame / 60.0);
            Assert.IsTrue(next.Left <= previous.Left && next.Top <= previous.Top);
            Assert.IsTrue(next.Right >= previous.Right && next.Bottom >= previous.Bottom);
            previous = next;
        }
    }

    [TestMethod]
    public void KeepsAnOffScreenCardOriginWithinTheRegion()
    {
        Assert.AreEqual((0, 300, 450, 600), OverviewRevealGeometry.GetCutout(900, 600, -15, 700, .5));
    }
}
