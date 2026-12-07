using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class OverviewCardLayoutTests
{
    [TestMethod]
    public void DirectionalNavigationFollowsTheVisibleCardsAfterReordering()
    {
        OverviewCardRect[] cards =
        [
            new(100, 0, 100, 70),
            new(20, 84, 150, 100),
            new(0, 0, 80, 68),
            new(185, 90, 60, 84),
        ];

        Assert.AreEqual(0, OverviewCardLayout.FindDirectionalNeighbor(cards, 2, 1, vertical: false));
        Assert.AreEqual(1, OverviewCardLayout.FindDirectionalNeighbor(cards, 0, 1, vertical: true));
        Assert.AreEqual(3, OverviewCardLayout.FindDirectionalNeighbor(cards, 1, 1, vertical: false));
        Assert.AreEqual(2, OverviewCardLayout.FindDirectionalNeighbor(cards, 2, -1, vertical: true));
    }

    [TestMethod]
    public void AutomaticPagesFitWithoutOverlapAcrossSizesAndAspectRatios()
    {
        foreach (var area in new[] { new OverviewCardRect(0, 130, 1340, 560),
            new OverviewCardRect(0, 70, 640, 280), new OverviewCardRect(0, 20, 180, 90) })
        {
            for (var count = 1; count <= 12; count++)
            {
                for (var columns = 1; columns <= 4; columns++)
                {
                    var aspects = Enumerable.Range(0, count)
                        .Select(i => i % 3 == 0 ? 0.6 : i % 3 == 1 ? 3 : double.NaN)
                        .ToArray();
                    var cards = OverviewCardLayout.Create(aspects, columns, area, 18, 30);
                    Assert.HasCount(count, cards);
                    for (var i = 0; i < cards.Length; i++)
                    {
                        Assert.IsTrue(area.Contains(cards[i]));
                        for (var j = 0; j < i; j++) Assert.IsFalse(cards[i].Overlaps(cards[j]));
                    }
                }
            }
        }
    }

    [TestMethod]
    public void FitsTallAndUltrawidePreviewFramesWithoutStretching()
    {
        var area = new OverviewCardRect(6, 6, 240, 160);
        Assert.AreEqual(new OverviewCardRect(102, 6, 48, 160), OverviewCardLayout.FitPreview(area, 0.3));
        Assert.AreEqual(new OverviewCardRect(6, 62, 240, 48), OverviewCardLayout.FitPreview(area, 5));
        var cards = OverviewCardLayout.Create([0.3, 5], 2, new(0, 0, 900, 600), 18, 30);
        Assert.AreEqual(0.3, cards[0].Width / (cards[0].Height - 30), 0.001);
        Assert.AreEqual(5, cards[1].Width / (cards[1].Height - 30), 0.001);
    }

    [TestMethod]
    public void SameShapeWindowsStayEquallyLargeAcrossThePage()
    {
        var area = new OverviewCardRect(0, 100, 1440, 600);
        var cards = OverviewCardLayout.Create([1.6, 1.6, 1.6, 1.6, 1.6, 1.6], 3, area, 18, 30);
        Assert.IsTrue(cards.All(card => card.Width >= 380));
        Assert.AreEqual(cards[0].Width, cards[5].Width, 0.001);
        Assert.AreEqual(cards[0].X - area.X, area.Right - cards[2].Right, 0.001);
        Assert.AreEqual(cards[1].X - cards[0].Right, cards[2].X - cards[1].Right, 0.001);
    }

    [TestMethod]
    public void WideRowLeavesRoomToGrowTheOtherRow()
    {
        var area = new OverviewCardRect(0, 100, 1440, 640);
        var cards = OverviewCardLayout.Create([4, 4, 4, 1.2, 1.2, 1.2], 3, area, 18, 30);
        Assert.IsGreaterThan(cards[0].Height * 2, cards[3].Height);
        Assert.AreEqual(18, cards[0].X, 0.001);
        Assert.AreEqual(area.Right - 18, cards[5].Right, 0.001);
        Assert.IsGreaterThan(cards[0].Bottom, cards[3].Y);
    }

    [TestMethod]
    public void IncompletePortraitRowSpreadsAcrossAvailableWidth()
    {
        var area = new OverviewCardRect(10, 100, 1440, 600);
        var cards = OverviewCardLayout.Create([1.6, 1.6, 1.6, 0.6, 0.6], 3, area, 18, 30);
        var left = cards[3].X - area.X;
        Assert.AreEqual(left, cards[4].X - cards[3].Right, 0.001);
        Assert.AreEqual(left, area.Right - cards[4].Right, 0.001);
        Assert.IsGreaterThan(area.X + area.Width / 2, cards[4].X);
    }

    [TestMethod]
    public void FrequentWindowGetsMoreSpaceWithoutShrinkingTheWholeRow()
    {
        var area = new OverviewCardRect(0, 100, 1440, 420);
        var scales = OverviewCardLayout.UsageScales([0, 12, 2]);
        var cards = OverviewCardLayout.Create([1.6, 1.6, 1.6], 3, area, 18, 30, scales);
        Assert.IsGreaterThan(cards[0].Width, cards[1].Width);
        Assert.IsGreaterThan(cards[0].Width, cards[2].Width);
        Assert.IsGreaterThan(cards[2].Width, cards[1].Width);
        Assert.AreEqual(cards[0].X, area.Right - cards[2].Right, 0.001);
        Assert.AreEqual(1.6, cards[1].Width / (cards[1].Height - 30), 0.001);
    }

    [TestMethod]
    public void UsageDifferenceIsPreservedAcrossRowsWhenWidthAllows()
    {
        var area = new OverviewCardRect(0, 100, 1440, 600);
        var scales = OverviewCardLayout.UsageScales([0, 0, 7, 7]);
        var cards = OverviewCardLayout.Create([1.6, 1.6, 1.6, 1.6], 2, area, 18, 30, scales);
        Assert.IsGreaterThan(cards[0].Width, cards[2].Width);
        Assert.IsGreaterThan(cards[1].Bottom, cards[2].Y);
    }

    [TestMethod]
    public void CompactModeLimitsBothGapsAndStillFillsAvailableSpace()
    {
        var area = new OverviewCardRect(0, 100, 1440, 660);
        var wide = OverviewCardLayout.Create([4, 4, 4, 4, 4, 4], 3, area, 14, 30, maximumGap: 22);
        var narrow = OverviewCardLayout.Create([0.6, 0.6, 0.6, 0.6, 0.6], 3, area, 14, 30, maximumGap: 22);
        Assert.AreEqual(22, wide[3].Y - wide[0].Bottom, 0.001);
        Assert.AreEqual(22, narrow[4].X - narrow[3].Right, 0.001);
        Assert.AreEqual(narrow[3].X, area.Right - narrow[4].Right, 0.001);
        Assert.AreEqual(wide[0].Y - area.Y, area.Bottom - wide[3].Bottom, 0.001);
        Assert.IsGreaterThanOrEqualTo(1300, wide[2].Right - wide[0].X);
        Assert.IsTrue(narrow.All(area.Contains));
    }

    [TestMethod]
    public void ResizeGrowsToTheAdjacentCardAndStaysAtContact()
    {
        OverviewCardRect start = new(50, 50, 200, 150);
        OverviewCardRect area = new(0, 0, 1200, 800);
        OverviewCardRect[] neighbors = [new(300, 75, 120, 110)];
        Assert.AreEqual(start with { Width = 249 }, OverviewCardLayout.LimitResize(start, 249, 150, area, neighbors));
        var limit = start with { Width = 250 };
        Assert.AreEqual(limit, OverviewCardLayout.LimitResize(start, 251, 150, area, neighbors));
        Assert.AreEqual(limit, OverviewCardLayout.LimitResize(start, 700, 150, area, neighbors));
        Assert.IsFalse(limit.Overlaps(neighbors[0]));
    }

    [TestMethod]
    public void DiagonalResizeStopsOnFirstContactIncludingAFastSweep()
    {
        OverviewCardRect start = new(30, 30, 160, 200);
        OverviewCardRect area = new(0, 0, 1200, 800);
        OverviewCardRect[] neighbors = [new(250, 150, 100, 100)];
        // The final rectangle would be above the obstacle, but would cross it on the way.
        var limit = OverviewCardLayout.LimitResize(start, 400, 90, area, neighbors);
        Assert.AreEqual(250, limit.Right, 0.001);
        Assert.AreEqual(172.5, limit.Height, 0.001);
        Assert.IsFalse(limit.Overlaps(neighbors[0]));
    }

    [TestMethod]
    public void NarrowAndPreviouslyOverlappingCardsCanShrinkWithoutJumping()
    {
        OverviewCardRect start = new(30, 30, 80, 120);
        OverviewCardRect area = new(0, 0, 1200, 800);
        Assert.AreEqual(start with { Width = 83 }, OverviewCardLayout.LimitResize(start, 83, 120, area, []));
        OverviewCardRect[] neighbors = [new(90, 110, 150, 150)];
        Assert.AreEqual(start with { Height = 75 }, OverviewCardLayout.LimitResize(start, 160, 75, area, neighbors));
    }

    [TestMethod]
    public void AStaleSavedPositionCannotCoverAnAutomaticCard()
    {
        var area = new OverviewCardRect(0, 120, 900, 600);
        var cards = OverviewCardLayout.Create([1.5, 1.6, 1.4], 3, area, 18, 30);
        var original = cards[0];
        Assert.IsFalse(OverviewCardLayout.TryKeepPlacement(cards, 0, area, cards[1], 6));
        Assert.AreEqual(original, cards[0]);
    }

    [TestMethod]
    public void KeepsFreeManualPositionsButRejectsCollisionsAndOldMonitorBounds()
    {
        var area = new OverviewCardRect(0, 80, 800, 640);
        OverviewCardRect[] cards = [new(10, 90, 150, 100), new(200, 90, 160, 100)];
        var wanted = new OverviewCardRect(110, 340, 170, 140);
        Assert.IsTrue(OverviewCardLayout.TryKeepPlacement(cards, 0, area, wanted, 6));
        Assert.AreEqual(wanted, cards[0]);
        Assert.IsFalse(OverviewCardLayout.TryKeepPlacement(cards, 1, area, wanted, 6));
        Assert.IsFalse(OverviewCardLayout.TryKeepPlacement(cards, 1, area, wanted with { Y = 40 }, 6));
        Assert.IsFalse(OverviewCardLayout.TryKeepPlacement(cards, 1, area, wanted with { Width = double.NaN }, 6));
        Assert.AreEqual(new OverviewCardRect(200, 90, 160, 100), cards[1]);
    }
}
