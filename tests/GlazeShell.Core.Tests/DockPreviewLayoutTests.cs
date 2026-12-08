using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockPreviewLayoutTests
{
    [TestMethod]
    public void MixedRowFramesFollowTheirOwnAspectRatios()
    {
        var row = DockPreviewLayout.Create([3, 1, .5], 700, 160);
        Assert.HasCount(3, row);
        Assert.AreEqual(3d, row[0].Width / row[0].Height, .001);
        Assert.AreEqual(1d, row[1].Width / row[1].Height, .001);
        Assert.AreEqual(.5, row[2].Width / row[2].Height, .001);
        Assert.IsGreaterThan(row[0].Height, row[2].Height);
        Assert.IsGreaterThan(row[0].X + row[0].Width, row[1].X);
        Assert.AreEqual(row[0].Y + row[0].Height / 2, row[2].Y + row[2].Height / 2, .001);
    }

    [TestMethod]
    public void NarrowMonitorShrinksAllFramesWithoutCroppingOrOverlap()
    {
        var row = DockPreviewLayout.Create([2.4, .45, 1], 244, 83);
        Assert.AreEqual(244, row[^1].SlotX + row[^1].SlotWidth, .001);
        Assert.AreEqual(2.4, row[0].Width / row[0].Height, .001);
        Assert.AreEqual(.45, row[1].Width / row[1].Height, .001);
        Assert.AreEqual(DockPreviewLayout.Gap, row[2].SlotX - row[1].SlotX - row[1].SlotWidth, .001);
        Assert.IsTrue(row.All(card => card.Y >= 0 && card.Y + card.Height <= 83));
    }

    [TestMethod]
    public void TallPreviewKeepsPaddedHitSlotAndShrinksOnAnExceptionallyNarrowRow()
    {
        var row = DockPreviewLayout.Create([.12, 1, 2.4], 300, 128);
        var tall = row[0];
        Assert.AreEqual(.12, tall.Width / tall.Height, .001);
        Assert.IsGreaterThanOrEqualTo(58, tall.SlotWidth);
        Assert.AreEqual(tall.SlotX + tall.SlotWidth / 2, tall.X + tall.Width / 2, .001);
        var narrow = DockPreviewLayout.Create([.12, 1, 2.4], 90, 128);
        Assert.IsTrue(narrow.All(card => card.SlotWidth >= 24 && card.Width > 0));
        Assert.AreEqual(90, narrow[^1].SlotX + narrow[^1].SlotWidth, .001);
    }

    [TestMethod]
    public void UnknownSourceUsesFallbackAndUnusableScreenReturnsNoCards()
    {
        var row = DockPreviewLayout.Create([double.NaN], 300, 150);
        Assert.AreEqual(1.6, row[0].Width / row[0].Height, .001);
        Assert.IsEmpty(DockPreviewLayout.Create([1, 1], 6, 100));
    }
}
