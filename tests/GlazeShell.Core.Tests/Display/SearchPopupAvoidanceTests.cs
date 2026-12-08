using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class SearchPopupAvoidanceTests
{
    private static readonly SearchPopupPlacement Search = new(39, 440, 150);

    [TestMethod]
    public void RightToastKeepsItsNormalHeightWhenItDoesNotOverlap()
    {
        Assert.AreEqual((1280d, 39d), SearchPopupAvoidance.Resolve(1280, 39, 240, 52, Search, 1536, 864, 8));
    }

    [TestMethod]
    public void IntersectingPanelMovesDownAndRightOnlyAsFarAsScreenAllows()
    {
        Assert.AreEqual((594d, 197d), SearchPopupAvoidance.Resolve(540, 39, 422, 240, Search, 1024, 800, 8));
    }

    [TestMethod]
    public void ExistingStackBelowSearchDoesNotMove()
    {
        Assert.AreEqual((540d, 220d), SearchPopupAvoidance.Resolve(540, 220, 422, 240, Search, 1024, 800, 8));
    }

    [TestMethod]
    public void ShortDisplayUsesAvailableSpaceBesideSearchInsteadOfGoingOffscreen()
    {
        Assert.AreEqual((878d, 39d), SearchPopupAvoidance.Resolve(760, 39, 240, 360, Search, 1300, 425, 8));
    }
}
