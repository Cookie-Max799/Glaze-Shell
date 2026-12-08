using GlazeShell.Windows.Shell;
using Windows.Graphics.Imaging;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class DesktopDragArtworkTests
{
    [TestMethod]
    public void FallbackIsATinyPremultipliedFileImageWithClearOutside()
    {
        using var bitmap = DesktopDragArtwork.CreateFallback();
        Assert.AreEqual(36, bitmap.PixelWidth);
        Assert.AreEqual(40, bitmap.PixelHeight);
        Assert.AreEqual(BitmapAlphaMode.Premultiplied, bitmap.BitmapAlphaMode);
        var pixels = DesktopDragArtwork.CreatePixels();
        Assert.AreEqual((byte)0, pixels[3]);
        Assert.AreEqual((byte)255, pixels[(20 * bitmap.PixelWidth + 18) * 4 + 3]);
    }
}
