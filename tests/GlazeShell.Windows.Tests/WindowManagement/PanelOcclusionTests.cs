using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class PanelOcclusionTests
{
    private static readonly PixelRect Top = new(0, 0, 1200, 35);
    private static readonly PixelRect Dock = new(340, 900, 520, 80);
    private static readonly nint Moving = 7;

    [TestMethod]
    public void LiveFrameReplacesStaleCachedPositionForBothPanels()
    {
        List<(nint Window, PixelRect Bounds)> cached = [(Moving, new(400, 800, 500, 300))];

        var liveAtTop = new PixelRect(400, -50, 500, 300);
        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Top, cached, Moving, liveAtTop));
        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Dock, cached, Moving, liveAtTop));

        var liveAtDock = new PixelRect(400, 810, 500, 250);
        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Top, cached, Moving, liveAtDock));
        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Dock, cached, Moving, liveAtDock));
    }

    [TestMethod]
    public void DraggingDoesNotIgnoreOtherWindowsOrCountTouchingEdgesAsOverlap()
    {
        List<(nint Window, PixelRect Bounds)> cached =
        [
            (Moving, new(500, 850, 300, 180)),
            ((nint)8, new(500, 830, 300, 200)),
        ];
        var liveBesideTop = new PixelRect(300, 35, 400, 600);

        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Top, cached, Moving, liveBesideTop));
        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Dock, cached, Moving, liveBesideTop));
    }
}
