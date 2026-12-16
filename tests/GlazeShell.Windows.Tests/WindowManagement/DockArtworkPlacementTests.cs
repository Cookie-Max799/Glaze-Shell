using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
[DoNotParallelize]
public sealed class DockArtworkPlacementTests
{
    [TestMethod]
    public void TranslatingDockArtworkKeepsItsSurfaceSizeAndDoesNotShowAHiddenLayer()
    {
        using var layer = new LayeredDockArtwork(0, clickThrough: true);
        var origin = new PixelRect(28, 35, 24, 20);
        var pixels = new byte[origin.Width * origin.Height * 4];
        Array.Fill(pixels, (byte)255);
        Assert.IsTrue(layer.Present(origin, pixels));
        var moved = origin with { Y = 56 };
        Assert.IsTrue(layer.TryMove(moved));
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(layer.Handle, out var bounds));
        Assert.AreEqual(moved, bounds);
        Assert.IsFalse(layer.TryMove(moved with { Width = 40 }));

        layer.Hide();
        Assert.IsFalse(layer.TryMove(origin));
    }
}
