using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class StartMenuResizeRegionTests
{
    [TestMethod]
    public void StagedRegionTracksGrowingAndShrinkingWindowBoundsWithoutRedraw()
    {
        using var window = new Win32TestWindow("Start menu resize mask");
        var region = Gdi32.CreateRectRgn(0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, region);
        try
        {
            foreach (var (width, height) in new[] { (420, 320), (480, 450), (350, 300) })
            {
                var bounds = new PixelRect(0, 0, width, height);
                Assert.IsTrue(OverlayWindow.ApplyRoundedRegion(window.Handle, new PixelRegion(bounds, 10), redraw: false));
                Assert.IsTrue(User32.SetWindowPos(window.Handle, 0, 0, 0, width, height,
                    User32.SwpNoMove | User32.SwpNoZOrder | User32.SwpNoActivate));

                Assert.IsGreaterThan(0, GetWindowRgn(window.Handle, region));
                Assert.IsTrue(PtInRegion(region, width - 1, height / 2));
                Assert.IsTrue(PtInRegion(region, width / 2, height - 1));
                Assert.IsFalse(PtInRegion(region, width + 1, height / 2));
                Assert.IsFalse(PtInRegion(region, width / 2, height + 1));
                Assert.IsFalse(PtInRegion(region, 0, 0));
            }
        }
        finally
        {
            _ = Gdi32.DeleteObject(region);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowRgn(nint window, nint region);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PtInRegion(nint region, int x, int y);
}
