using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class TopBarIconContrastTests
{
    [TestMethod]
    public void LightGlassSoftensDarkInkWithoutLosingContrast()
    {
        var ink = new GlazeColor(28, 29, 33);
        var glass = new GlazeColor(218, 223, 231, 120);
        var backdrop = new GlassBackdrop(new(157, 167, 182), new(126, 136, 152), new(200, 202, 209));
        var painted = backdrop.Under(glass);
        var glyph = TopBarIconContrast.Resolve(ink, glass, backdrop);

        Assert.IsGreaterThan(ink.RelativeLuminance, glyph.RelativeLuminance);
        AssertReadable(glyph, painted);
    }

    [TestMethod]
    public void DarkGlassSoftensWhiteInkWithoutLosingContrast()
    {
        var glass = new GlazeColor(57, 48, 65, 144);
        var backdrop = new GlassBackdrop(new(83, 75, 91), new(20, 19, 24), new(133, 127, 150));
        var glyph = TopBarIconContrast.Resolve(GlazeColor.White, glass, backdrop);

        Assert.IsLessThan(GlazeColor.White.RelativeLuminance, glyph.RelativeLuminance);
        AssertReadable(glyph, backdrop.Under(glass));
    }

    [TestMethod]
    public void OpaqueGlassUsesItsOwnColorWhenNoWallpaperIsSampled()
    {
        var glass = new GlazeColor(166, 168, 172);
        var glyph = TopBarIconContrast.Resolve(new(29, 30, 32), glass, null);
        Assert.IsGreaterThanOrEqualTo(4.5, glyph.ContrastRatio(glass));
    }

    private static void AssertReadable(GlazeColor glyph, GlassBackdrop painted)
    {
        Assert.AreEqual((byte)255, glyph.A);
        Assert.IsGreaterThanOrEqualTo(4.5, glyph.ContrastRatio(painted.Dark));
        Assert.IsGreaterThanOrEqualTo(4.5, glyph.ContrastRatio(painted.Average));
        Assert.IsGreaterThanOrEqualTo(4.5, glyph.ContrastRatio(painted.Bright));
    }
}
