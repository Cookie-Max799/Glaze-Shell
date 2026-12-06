using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class OverviewCardLayoutTests
{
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
                    var cards = OverviewCardLayout.Create(aspects, columns, 14, area, 18, 30);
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
    public void AStaleSavedPositionCannotCoverAnAutomaticCard()
    {
        var area = new OverviewCardRect(0, 120, 900, 600);
        var cards = OverviewCardLayout.Create([1.5, 1.6, 1.4], 3, 0, area, 18, 30);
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
