using System.Drawing;
using System.Runtime.InteropServices;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class LayeredDockArtworkTests
{
    [TestMethod]
    public void PaintedPixelsClaimTheMouseWithoutActivationAndFirstClickReachesTheDock()
    {
        using var owner = new Win32TestWindow("Glaze layered test owner");
        using var artwork = new LayeredDockArtwork(owner.Handle);
        artwork.OwnsInputAt = (x, y) => x == 15 && y == 23;
        var messages = new List<(int X, int Y, uint Message)>();
        artwork.PointerMessage += (x, y, message, _) => messages.Add((x, y, message));
        var pixels = new byte[16 * 16 * 4];
        Array.Fill(pixels, (byte)255);
        Assert.IsTrue(artwork.Present(new PixelRect(10, 20, 16, 16), pixels));

        Assert.AreEqual((nint)1, SendMessageW(artwork.Handle, 0x0084, 0, Position(15, 23)));
        Assert.AreEqual((nint)(-1), SendMessageW(artwork.Handle, 0x0084, 0, Position(16, 23)));
        Assert.AreEqual((nint)3, SendMessageW(artwork.Handle, 0x0021, 0, 0)); // MA_NOACTIVATE

        var before = GetCursor();
        try
        {
            Assert.AreEqual((nint)1, SendMessageW(artwork.Handle, 0x0020, 0, Position(1, 0x0200)));
            Assert.AreEqual(LoadCursorW(0, 32512), GetCursor());
        }
        finally { _ = SetCursor(before); }

        _ = SendMessageW(artwork.Handle, 0x0201, 1, Position(5, 3));
        _ = SendMessageW(artwork.Handle, 0x0202, 0, Position(5, 3));
        CollectionAssert.AreEqual(new[] { (15, 23, 0x0201u), (15, 23, 0x0202u) }, messages.ToArray());
    }

    [TestMethod]
    public void DesktopDragMakesPaintedArtworkPassThroughToTheDockUntilTheDragEnds()
    {
        const int transparentInputStyle = 0x20;
        using var owner = new Win32TestWindow("Glaze layered drop test owner");
        using var artwork = new LayeredDockArtwork(owner.Handle);
        artwork.OwnsInputAt = (_, _) => true;
        artwork.SetInputTransparent(true);
        Assert.IsTrue(artwork.Present(new PixelRect(10, 20, 1, 1), [255, 255, 255, 255]));
        var point = Position(10, 20);
        Assert.AreEqual((nint)(-1), SendMessageW(artwork.Handle, 0x0084, 0, point));
        Assert.AreNotEqual(nint.Zero, User32.GetWindowLongPtr(artwork.Handle, User32.GwlExStyle) & transparentInputStyle);

        artwork.SetInputTransparent(false);
        Assert.AreEqual((nint)1, SendMessageW(artwork.Handle, 0x0084, 0, point));
        Assert.AreEqual(nint.Zero, User32.GetWindowLongPtr(artwork.Handle, User32.GwlExStyle) & transparentInputStyle);

        artwork.SetInputTransparent(true);
        Assert.AreEqual((nint)(-1), SendMessageW(artwork.Handle, 0x0084, 0, point));
        Assert.AreNotEqual(nint.Zero, User32.GetWindowLongPtr(artwork.Handle, User32.GwlExStyle) & transparentInputStyle);
    }

    [TestMethod]
    public void GeniePresentsTheCroppedFrameAtItsScreenPosition()
    {
        using var owner = new Win32TestWindow("Glaze cropped Genie test");
        using var artwork = new LayeredDockArtwork(owner.Handle, clickThrough: true);
        var origin = new RectangleF(55, 60, 300, 180);
        var target = new PointF(455, 330);
        var picture = new WindowPreviewFrame(1, 1, [80, 90, 100, 255]);

        foreach (var progress in new[] { .95, .25, 0d, .7 })
        {
            Assert.IsTrue(artwork.PresentGenie(origin, target, picture, progress));
            Assert.IsTrue(OverlayWindow.TryGetWindowBounds(artwork.Handle, out var actual));
            var expected = new WindowGenieMotion.Frame(origin, target, progress).Bounds;
            Assert.AreEqual(new PixelRect(expected.X, expected.Y, expected.Width, expected.Height), actual);
        }

        Assert.IsTrue(artwork.PresentGenie(origin, target, picture, 1));
        Assert.IsFalse(User32.IsWindowVisible(artwork.Handle));
    }

    [TestMethod]
    public void DelayedAnimationFramesCannotRecreateDisposedArtwork()
    {
        using var owner = new Win32TestWindow("Glaze delayed layered frame test");
        using var artwork = new LayeredDockArtwork(owner.Handle, clickThrough: true);
        var origin = new RectangleF(55, 60, 300, 180);
        var target = new PointF(455, 330);
        var picture = new WindowPreviewFrame(1, 1, [80, 90, 100, 255]);

        Assert.IsTrue(artwork.PresentGenie(origin, target, picture, 0.25));
        var window = artwork.Handle;
        Assert.AreNotEqual(nint.Zero, window);
        artwork.Dispose();

        Assert.IsFalse(User32.IsWindow(window));
        Assert.IsFalse(artwork.PresentGenie(origin, target, picture, 0.5));
        Assert.IsFalse(artwork.Present(new PixelRect(55, 60, 1, 1), [80, 90, 100, 255]));
        Assert.AreEqual(nint.Zero, artwork.Handle);
    }

    private static nint Position(int x, int y) => (nint)((y << 16) | (x & 0xFFFF));

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetCursor();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadCursorW(nint instance, nint cursor);
}
