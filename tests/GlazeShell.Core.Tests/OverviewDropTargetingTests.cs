using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class OverviewDropTargetingTests
{
    [TestMethod]
    public void TallPreviewCanReachStripWhilePointerIsStillBelowIt()
    {
        Assert.AreEqual(110.0, OverviewDropTargeting.RaisedCardProbeY(290, 420, 180));
        Assert.AreEqual(0.0, OverviewDropTargeting.RaisedCardProbeY(60, 420, 180));
        Assert.IsNull(OverviewDropTargeting.RaisedCardProbeY(405, 420, 180));
        Assert.IsNull(OverviewDropTargeting.RaisedCardProbeY(290, 420, 3));
    }

    [TestMethod]
    public void LowerDesktopReachPreservesColumnBoundaries()
    {
        Assert.IsTrue(OverviewDropTargeting.IsBelowCard(175, 140, 150, 300, 100));
        Assert.IsFalse(OverviewDropTargeting.IsBelowCard(149, 140, 150, 300, 100));
        Assert.IsFalse(OverviewDropTargeting.IsBelowCard(175, 153, 150, 300, 100));
    }

    [TestMethod]
    public void SideRailsHaveMoreReachButRequireDeliberateHorizontalMotion()
    {
        Assert.AreEqual(-1, OverviewDropTargeting.SideDirection(40, 1000, -70, -5));
        Assert.AreEqual(1, OverviewDropTargeting.SideDirection(962, 1000, 70, 5));
        Assert.AreEqual(0, OverviewDropTargeting.SideDirection(40, 1000, -3, -120));
        Assert.AreEqual(0, OverviewDropTargeting.SideDirection(40, 1000, 60, 0));
        Assert.AreEqual(0, OverviewDropTargeting.SideDirection(40, 100, -60, 0));
    }

    [TestMethod]
    public void SoftTargetsNeedBriefStableFeedbackBeforeReleaseCommits()
    {
        Assert.IsFalse(OverviewDropTargeting.CanCommitForgivingTarget(true, 80));
        Assert.IsFalse(OverviewDropTargeting.CanCommitForgivingTarget(false, 600));
        Assert.IsTrue(OverviewDropTargeting.CanCommitForgivingTarget(true, 130));
    }
}
