using GlazeShell.Windows.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class PanelOcclusionTests
{
    private static readonly PixelRect Top = new(0, 0, 1200, 35);
    private static readonly PixelRect Dock = new(340, 900, 520, 80);
    private static readonly nint Moving = 7;

    [TestMethod]
    public void FloatingShelfCannotHideTheDockEvenWhenTheRectsIntersect()
    {
        const uint popup = 0x80000000;
        var window = User32.CreateWindowExW(0, "Static", "Shelf bounds test", popup,
            -25000, -25000, 640, 380, 0, 0, 0, 0);
        try
        {
            Assert.AreNotEqual(nint.Zero, window);
            OverlayWindow.ShowWithoutActivation(window);
            Assert.IsTrue(PanelOcclusion.TryGetVisibleFrame(window, out var extent));
            Assert.IsTrue(PanelOcclusion.IntersectsWindow(window, extent));
            using var shelf = SwitcherExcludedWindow.TryAttach(window);
            Assert.IsNotNull(shelf);
            OverlayWindow.SetNonActivating(window, false);
            Assert.IsFalse(PanelOcclusion.IntersectsWindow(window, extent));
        }
        finally { if (window != 0) _ = User32.DestroyWindow(window); }
    }

    [TestMethod]
    public void OnlyAWindowFillingTheDocksOwnMonitorCountsAsLandedFullscreen()
    {
        var monitorWork = new PixelRect(-1920, 0, 1920, 1032);
        Assert.IsTrue(PanelOcclusion.CoversWorkArea(new(-1920, 0, 1920, 1080), monitorWork, 8));
        Assert.IsTrue(PanelOcclusion.CoversWorkArea(new(-1916, 4, 1912, 1028), monitorWork, 8));
        Assert.IsFalse(PanelOcclusion.CoversWorkArea(new(-960, 0, 960, 1080), monitorWork, 8));
        Assert.IsFalse(PanelOcclusion.CoversWorkArea(new(0, 0, 1920, 1080), monitorWork, 8));
    }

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
    public void BackgroundWindowKeepsPanelsHiddenBehindSmallerWindow()
    {
        List<(nint Window, PixelRect Bounds)> visible =
        [
            ((nint)8, new(200, 150, 750, 650)),
            ((nint)9, new(0, 0, 1200, 980)),
        ];

        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Top, visible, 0, null));
        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Dock, visible, 0, null));

        visible[1] = ((nint)9, new(0, 0, 1200, 900));
        Assert.IsTrue(PanelOcclusion.IntersectsCurrent(Top, visible, 0, null));
        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Dock, visible, 0, null));

        visible.RemoveAt(1);
        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Top, visible, 0, null));
        Assert.IsFalse(PanelOcclusion.IntersectsCurrent(Dock, visible, 0, null));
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
