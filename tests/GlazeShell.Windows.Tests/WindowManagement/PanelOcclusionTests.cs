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
    public void ForegroundDwmFrameIgnoresUnrelatedLargeWindowAndHandlesEachPanelSeparately()
    {
        using var background = new Win32TestWindow("Unrelated window");
        using var selected = new Win32TestWindow("Selected window");
        const uint flags = User32.SwpNoActivate | User32.SwpShowWindow;
        Assert.IsTrue(User32.SetWindowPos(background.Handle, 0, 0, 0, 1200, 980, flags));
        Assert.IsTrue(User32.SetWindowPos(selected.Handle, 0, 200, 150, 750, 650, flags));
        Assert.IsTrue(PanelOcclusion.TryGetOccludingWindowBounds(selected.Handle, out var frame));
        Assert.IsTrue(PanelOcclusion.TryGetOccludingWindowBounds(background.Handle, out _));

        // DWM reports physical coordinates, while test SetWindowPos is subject to DPI virtualization.
        var top = new PixelRect(frame.X + 20, frame.Y - 40, 100, 25);
        var dock = new PixelRect(frame.X + 20, frame.Y + frame.Height + 15, 100, 25);
        Assert.IsTrue(PanelOcclusion.IntersectsForegroundOrMoving(dock, background.Handle));
        Assert.IsFalse(PanelOcclusion.IntersectsForegroundOrMoving(top, selected.Handle));
        Assert.IsFalse(PanelOcclusion.IntersectsForegroundOrMoving(dock, selected.Handle));
        Assert.IsTrue(PanelOcclusion.IntersectsForegroundOrMoving(dock with { Y = dock.Y - 40 }, selected.Handle));

        var drag = top with { Width = 200, Height = 50 };
        Assert.IsTrue(PanelOcclusion.IntersectsForegroundOrMoving(top, selected.Handle, selected.Handle, drag));
        Assert.IsFalse(PanelOcclusion.IntersectsForegroundOrMoving(dock, selected.Handle, selected.Handle, drag));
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
