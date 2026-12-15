using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class DockGroupVisibilityTests
{
    [TestMethod]
    public void UncoveredEndSurvivesWhenAnotherWindowOverlapsTheStrip()
    {
        var panel = new PixelRect(600, 1074, 600, 6);
        var covered = new PixelRect(900, 300, 500, 780);
        Assert.AreEqual(new PixelRect(600, 1074, 300, 6),
            PanelOcclusion.UncoveredSpan(panel, [((nint)1, covered)], 0, null, false));
    }

    [TestMethod]
    public void FullscreenCoversTheStripButActiveWindowAboveDoesNot()
    {
        var panel = new PixelRect(600, 1074, 600, 6);
        Assert.AreEqual(panel,
            PanelOcclusion.UncoveredSpan(panel, [((nint)1, new PixelRect(0, 0, 1920, 850))], 0, null, false));
        Assert.AreEqual(default(PixelRect),
            PanelOcclusion.UncoveredSpan(panel, [((nint)1, new PixelRect(0, 0, 1920, 1080))], 0, null, false));
    }

    [TestMethod]
    public void ADraggedWindowUsesItsLatestBoundsAndTiesPreferTheDock()
    {
        var panel = new PixelRect(600, 1074, 600, 6);
        var old = new PixelRect(600, 300, 600, 800);
        var moved = new PixelRect(850, 300, 100, 800);
        Assert.AreEqual(new PixelRect(950, 1074, 250, 6),
            PanelOcclusion.UncoveredSpan(panel, [((nint)1, old)], (nint)1, moved, true));
    }
}
