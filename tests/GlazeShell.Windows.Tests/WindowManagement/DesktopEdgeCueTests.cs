using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class DesktopEdgeCueTests
{
    private const int Width = 96;
    private const int Height = 132;
    private const uint BaseColor = 0x221C48;
    private const uint Accent = 0xC9BEFF;
    private const uint Foreground = 0xF8F4FF;

    [TestMethod]
    public void CueGrowsFromBeadAndKeepsTransparencyAtScaledResolution()
    {
        var bead = Render(-1, false, 0);
        var arrow = Render(-1, false, 1);

        Assert.IsGreaterThan(bead.Count(IsOpaque) * 6, arrow.Count(IsOpaque));
        Assert.AreEqual(0, arrow[0]);
        Assert.AreEqual(0, arrow[Width - 1]);
        Assert.AreEqual(0, arrow[^1]);
        Assert.IsTrue(arrow.Any(pixel => Alpha(pixel) is > 0 and < 255));
        Assert.IsTrue(arrow.All(pixel =>
            ((pixel >> 16) & 255) <= Alpha(pixel) &&
            ((pixel >> 8) & 255) <= Alpha(pixel) &&
            (pixel & 255) <= Alpha(pixel)));
    }

    [TestMethod]
    public void DirectionMirrorsArrowAndCreateUsesPlusInSameSurface()
    {
        var left = Render(-1, false, 1);
        var right = Render(1, false, 1);
        var plus = Render(-1, true, 1);

        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Assert.AreEqual(left[y * Width + x], right[(y + 1) * Width - x - 1]);
                Assert.AreEqual(Alpha(left[y * Width + x]), Alpha(plus[y * Width + x]));
            }
        }
        CollectionAssert.AreNotEqual(left, plus);
    }

    private static bool IsOpaque(int pixel) => Alpha(pixel) == 255;
    private static int Alpha(int pixel) => (int)((uint)pixel >> 24);

    private static int[] Render(int direction, bool createDesktop, double progress)
    {
        var pixels = new int[Width * Height];
        DesktopEdgeCue.RenderPixels(pixels, Width, Height, 1.5, direction, createDesktop,
            progress, BaseColor, Accent, Foreground);
        return pixels;
    }
}
