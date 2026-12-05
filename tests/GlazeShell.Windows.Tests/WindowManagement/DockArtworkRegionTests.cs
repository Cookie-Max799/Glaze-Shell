using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class DockArtworkRegionTests
{
    [TestMethod]
    public void DockScanlineDoesNotPaintIntoAdjacentTransparentPixels()
    {
        using var window = new Win32TestWindow("Dock artwork region");
        Assert.IsTrue(OverlayWindow.ApplyRoundedRegions(window.Handle,
        [
            new PixelRegion(new PixelRect(0, 20, 200, 30), 8),
            new PixelRegion(new PixelRect(50, 9, 12, 1), 0),
        ], exactRectangles: true));

        var region = Gdi32.CreateRectRgn(0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, region);
        try
        {
            Assert.IsGreaterThan(0, GetWindowRgn(window.Handle, region));
            Assert.IsTrue(PtInRegion(region, 50, 9));
            Assert.IsTrue(PtInRegion(region, 61, 9));
            Assert.IsFalse(PtInRegion(region, 62, 9));
            Assert.IsFalse(PtInRegion(region, 50, 10));
            Assert.IsTrue(PtInRegion(region, 50, 25));
        }
        finally
        {
            _ = Gdi32.DeleteObject(region);
        }
    }

    [TestMethod]
    public void DockPerPixelLayerAcceptsTransparentAndTranslucentArtwork()
    {
        using var owner = new Win32TestWindow("Dock artwork owner");
        using var artwork = new LayeredDockArtwork(owner.Handle);
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(owner.Handle, out var ownerBounds));
        var pixels = new byte[8 * 8 * 4];
        pixels[2 * 4] = 60;
        pixels[2 * 4 + 3] = 128;
        Assert.IsTrue(artwork.Present(new PixelRect(ownerBounds.X, ownerBounds.Y, 8, 8), pixels));
        Assert.IsTrue(artwork.Present(new PixelRect(ownerBounds.X + 2, ownerBounds.Y, 8, 8), pixels));
        artwork.Hide();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowRgn(nint window, nint region);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
}
