using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class QuickSettingsPlacementTests
{
    [TestMethod]
    public void SeatsBelowTopBarAndAlignsWithTrailingEdgeOfStatusPill()
    {
        var placement = QuickSettingsPlacement.Resolve(1280, 900, 30, 1258);
        Assert.AreEqual(36d, placement.Top);
        Assert.AreEqual(22d, placement.Right);
        Assert.AreEqual(380d, placement.Width);
        Assert.AreEqual(852d, placement.MaxHeight);
    }

    [TestMethod]
    public void FitsNarrowShortMonitorWithSafeMargins()
    {
        var placement = QuickSettingsPlacement.Resolve(300, 240, 30, 285);
        Assert.AreEqual(12d, placement.Right);
        Assert.AreEqual(276d, placement.Width);
        Assert.AreEqual(192d, placement.MaxHeight);
    }

    [TestMethod]
    public void RejectsStaleAnchorsWithoutPushingThePanelOutsideTheMonitor()
    {
        var outside = QuickSettingsPlacement.Resolve(600, 900, 30, 630);
        var missing = QuickSettingsPlacement.Resolve(600, 900, 30, null);
        var staleLeft = QuickSettingsPlacement.Resolve(600, 900, 30, 30);
        Assert.AreEqual(12d, outside.Right);
        Assert.AreEqual(12d, missing.Right);
        Assert.AreEqual(208d, staleLeft.Right);
        Assert.AreEqual(36d, staleLeft.Top);
    }
}
