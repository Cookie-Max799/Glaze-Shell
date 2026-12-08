using System.Runtime.InteropServices;
using GlazeShell.Windows.Tests.WindowManagement;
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
        using var overview = new Win32TestWindow("Overview reveal mask test");
        var region = Gdi32.CreateRectRgn(0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, region);
        try
        {
            Assert.IsTrue(OverlayWindow.ApplyRevealCutout(overview.Handle, 400, 300, new PixelRect(190, 140, 20, 20)));
            Assert.AreEqual(3, GetWindowRgn(overview.Handle, region));
            Assert.IsFalse(PtInRegion(region, 200, 150));
            Assert.IsTrue(PtInRegion(region, 100, 100));

            Assert.IsTrue(OverlayWindow.ApplyRevealCutout(overview.Handle, 400, 300, new PixelRect(60, 60, 280, 180)));
            Assert.AreEqual(3, GetWindowRgn(overview.Handle, region));
            Assert.IsFalse(PtInRegion(region, 200, 150));
            Assert.IsFalse(PtInRegion(region, 100, 100));
            Assert.IsTrue(PtInRegion(region, 10, 10));

            OverlayWindow.HideWithoutActivation(overview.Handle);
            Assert.IsTrue(OverlayWindow.ResetRevealCutout(overview.Handle, 400, 300));
            Assert.AreEqual(2, GetWindowRgn(overview.Handle, region));
            Assert.IsTrue(PtInRegion(region, 200, 150));
            Assert.IsTrue(PtInRegion(region, 100, 100));
        }
        finally
        {
            _ = Gdi32.DeleteObject(region);
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(nint hwnd, nint result);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
}