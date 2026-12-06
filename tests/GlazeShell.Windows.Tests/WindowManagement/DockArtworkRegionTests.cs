using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class DockArtworkRegionTests
{
    [TestMethod]
    public void ExactWindowRegionPreservesSinglePixelScanline()
    {
        var previousDpiContext = SetThreadDpiAwarenessContext(-4);
        Assert.AreNotEqual(nint.Zero, previousDpiContext);
        try
        {
            var window = User32.CreateWindowExW(0, "STATIC", string.Empty, 0x8000_0000u,
                0, 0, 320, 200, 0, 0, 0, 0);
            Assert.AreNotEqual(nint.Zero, window);
            try
            {
                Assert.IsTrue(OverlayWindow.ApplyRoundedRegions(window,
                [
                    new PixelRegion(new PixelRect(0, 20, 200, 30), 8),
                    new PixelRegion(new PixelRect(50, 9, 12, 1), 0),
                ], exactRectangles: true));

                var region = Gdi32.CreateRectRgn(0, 0, 0, 0);
                Assert.AreNotEqual(nint.Zero, region);
                try
                {
                    Assert.AreEqual(3, GetWindowRgn(window, region));
                    for (var y = 8; y <= 10; y++)
                    {
                        for (var x = 49; x <= 62; x++)
                        {
                            Assert.AreEqual(y == 9 && x >= 50 && x < 62, PtInRegion(region, x, y),
                                $"Unexpected mask at ({x}, {y}), window DPI: {User32.GetDpiForWindow(window)}.");
                        }
                    }

                    Assert.IsTrue(PtInRegion(region, 50, 25));
                }
                finally
                {
                    _ = Gdi32.DeleteObject(region);
                }
            }
            finally
            {
                _ = User32.DestroyWindow(window);
            }
        }
        finally
        {
            _ = SetThreadDpiAwarenessContext(previousDpiContext);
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

    [TestMethod]
    public void DockPerPixelLayerRejectsIncompleteFrameAndAcceptsNextValidFrame()
    {
        using var owner = new Win32TestWindow("Dock artwork recovery");
        using var artwork = new LayeredDockArtwork(owner.Handle);
        var position = new PixelRect(48, 62, 8, 8);
        var pixels = new byte[8 * 8 * 4];
        pixels[3] = 128;

        Assert.IsFalse(artwork.Present(position, pixels[..^1]));
        Assert.IsFalse(artwork.Present(new PixelRect(0, 0, int.MaxValue, int.MaxValue), pixels));
        Assert.AreEqual(nint.Zero, artwork.Handle);

        Assert.IsTrue(artwork.Present(position, pixels));
        Assert.IsFalse(artwork.Present(new PixelRect(48, 62, 16, 16), pixels));
        Assert.IsTrue(artwork.Present(new PixelRect(50, 64, 8, 8), pixels));
    }

    [TestMethod]
    public void DockPerPixelLayerForwardsBothHalvesOfClickInScreenCoordinates()
    {
        using var owner = new Win32TestWindow("Dock input owner");
        using var artwork = new LayeredDockArtwork(owner.Handle);
        var position = new PixelRect(48, 62, 8, 8);
        var pixels = new byte[8 * 8 * 4];
        Array.Fill(pixels, (byte)255);
        var received = new List<(int X, int Y, uint Message)>();
        artwork.PointerMessage += (x, y, message, _) => received.Add((x, y, message));
        Assert.IsTrue(artwork.Present(position, pixels));

        var clientPoint = (nint)((4 << 16) | 3);
        _ = SendMessageW(artwork.Handle, 0x0201, 0, clientPoint);
        _ = SendMessageW(artwork.Handle, 0x0202, 0, clientPoint);

        Assert.HasCount(2, received);
        Assert.AreEqual((51, 66, 0x0201u), received[0]);
        Assert.AreEqual((51, 66, 0x0202u), received[1]);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowRgn(nint window, nint region);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
}
