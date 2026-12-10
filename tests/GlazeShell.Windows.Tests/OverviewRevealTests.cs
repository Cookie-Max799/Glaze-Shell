using System.Runtime.InteropServices;
using GlazeShell.Windows.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests;

[TestClass]
[DoNotParallelize]
public sealed class OverviewRevealTests
{
    [TestMethod]
    public void RevealCutsOutTheOverviewAndClearsMaskForNextOpening()
    {
        // The region API and these assertions use physical pixels. Creating the HWND here
        // puts both operations in the same DPI context, regardless of earlier UI tests.
        var previousDpi = SetThreadDpiAwarenessContext(-4);
        Assert.AreNotEqual(nint.Zero, previousDpi);
        nint overview = 0;
        nint region = 0;
        try
        {
            overview = User32.CreateWindowExW(0, "STATIC", string.Empty, 0x8000_0000u,
                0, 0, 400, 300, 0, 0, 0, 0);
            Assert.AreNotEqual(nint.Zero, overview);
            region = Gdi32.CreateRectRgn(0, 0, 0, 0);
            Assert.AreNotEqual(nint.Zero, region);
            Assert.IsTrue(OverlayWindow.ApplyRevealCutout(overview, 400, 300, new PixelRect(190, 140, 20, 20)));
            Assert.AreEqual(3, GetWindowRgn(overview, region));
            Assert.IsFalse(PtInRegion(region, 200, 150));
            Assert.IsTrue(PtInRegion(region, 100, 100));

            Assert.IsTrue(OverlayWindow.ApplyRevealCutout(overview, 400, 300, new PixelRect(60, 60, 280, 180)));
            Assert.AreEqual(3, GetWindowRgn(overview, region));
            Assert.IsFalse(PtInRegion(region, 200, 150));
            Assert.IsFalse(PtInRegion(region, 100, 100));
            Assert.IsTrue(PtInRegion(region, 10, 10));

            OverlayWindow.HideWithoutActivation(overview);
            Assert.IsTrue(OverlayWindow.ResetRevealCutout(overview, 400, 300));
            Assert.AreEqual(2, GetWindowRgn(overview, region));
            Assert.IsTrue(PtInRegion(region, 200, 150));
            Assert.IsTrue(PtInRegion(region, 100, 100));
        }
        finally
        {
            if (region != 0) _ = Gdi32.DeleteObject(region);
            if (overview != 0) _ = User32.DestroyWindow(overview);
            _ = SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint hwnd, nint result);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
}