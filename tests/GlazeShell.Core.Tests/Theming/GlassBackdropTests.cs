using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class GlassBackdropTests
{
    [TestMethod]
    public void ReadsBgraAndDiscardsIsolatedExtremes()
    {
        var pixels = Enumerable.Repeat(new byte[] { 210, 140, 80, 0 }, 100).SelectMany(x => x).ToArray();
        Array.Fill(pixels, (byte)255, 0, 4);
        Array.Fill(pixels, (byte)0, 4, 4);
        var sample = GlassBackdrop.FromBgra(pixels);
        Assert.AreEqual(new GlazeColor(80, 140, 210), sample.Dark);
        Assert.AreEqual(sample.Dark, sample.Bright);
        Assert.IsGreaterThan(sample.Average.R, sample.Average.B);
    }

    [TestMethod]
    public void PreservesSliderOnUniformBackgroundAndTintsOnlyTranslucentGlass()
    {
        var blue = new GlazeColor(10, 30, 88);
        var sample = new GlassBackdrop(blue, blue, blue);
        var theme = GlazePalette.Create(false, "stone", "stone", 0);
        foreach (var transparency in new[] { 0, 35, 65, 90 })
        {
            var alpha = GlazePalette.GlassAlphaFor(transparency);
            var result = sample.Resolve(theme, alpha);
            Assert.AreEqual(alpha, result.Opacity);
            if (transparency == 0) Assert.AreEqual(theme.Glass, result.Theme.Glass);
            else Assert.IsGreaterThan(result.Theme.Glass.R, result.Theme.Glass.B);
        }
    }

    [TestMethod]
    public void MixedBackgroundPreservesAllForegroundRolesAcrossThemes()
    {
        var mixed = new GlassBackdrop(new(145, 112, 134), GlazeColor.Black, GlazeColor.White);
        foreach (var light in new[] { true, false })
        foreach (var option in AccentPalette.All)
        foreach (var transparency in new[] { 0, 35, 70, 90 })
        {
            var theme = GlazePalette.Create(light, option.Id, option.Id, 0);
            var requested = GlazePalette.GlassAlphaFor(transparency);
            var (palette, alpha) = mixed.Resolve(theme, requested);
            Assert.IsTrue(alpha >= requested && (requested == 255 || alpha < 255));
            var result = mixed.Under(palette.Glass.WithAlpha(alpha));
            foreach (var surface in new[] { result.Dark, result.Average, result.Bright })
            foreach (var ink in new[] { palette.TextPrimary, palette.TextSecondary, palette.TextMuted, palette.AccentForeground })
                Assert.IsGreaterThanOrEqualTo(4.5, ink.ContrastRatio(surface), $"{light} {option.Id} {transparency} {ink} {surface}");
        }
    }

    [TestMethod]
    public void EqualAveragesWithDifferentRangesNeedDifferentProtection()
    {
        var gray = new GlazeColor(180, 180, 180);
        var calm = new GlassBackdrop(gray, gray, gray);
        var mixed = new GlassBackdrop(gray, GlazeColor.Black, GlazeColor.White);
        var theme = GlazePalette.Create(true, null, null, 0);
        Assert.IsFalse(calm.SimilarTo(mixed));
        Assert.IsLessThan(mixed.Resolve(theme, 26).Opacity, calm.Resolve(theme, 26).Opacity);
    }
}
