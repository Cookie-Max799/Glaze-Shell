using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class OverviewContrastTests
{
    [TestMethod]
    public void MixedWallpaperCardsRemainReadableWithBothTopBarPalettes()
    {
        foreach (var light in new[] { false, true })
        {
            foreach (var luminance in new[] { 0.02, 0.29, 0.3, 0.85 })
            {
                var app = GlazePalette.Create(light, "graphite", "blue");
                var theme = GlazePalette.ResolveInsetTheme(app, "graphite", "blue", luminance);
                var fill = GlazePalette.InsetSurface(theme);
                var border = OverviewContrast.Outline(theme.Border, fill);
                var button = OverviewContrast.ButtonState(fill, theme.TextSecondary, theme.AccentForeground, 0.24);
                Assert.AreEqual(luminance >= 0.3, theme.IsLight);
                Assert.AreEqual(byte.MaxValue, border.A);
                Assert.IsGreaterThanOrEqualTo(3.0, border.ContrastRatio(fill));
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(fill));
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextSecondary.ContrastRatio(button));
            }
        }
    }

    [TestMethod]
    public void SelectionKeepsCaptionsAndMarkerReadableWithoutAnOutline()
    {
        foreach (var light in new[] { false, true })
        foreach (var color in AccentPalette.All)
        foreach (var accent in AccentPalette.All)
        {
            var app = GlazePalette.Create(light, color.Id, accent.Id);
            var theme = GlazePalette.ResolveInsetTheme(app, color.Id, accent.Id, light ? 0.9 : 0.08);
            var fill = GlazePalette.InsetSurface(theme);
            var selected = OverviewContrast.ButtonState(fill, theme.TextSecondary, theme.AccentForeground, 0.30);
            var marker = OverviewContrast.SelectionMarker(theme.AccentForeground, fill, selected);
            var edge = OverviewContrast.Separator(fill, theme.TextSecondary);

            Assert.IsLessThan(2.0, edge.ContrastRatio(fill));
            Assert.AreNotEqual(fill, selected);
            foreach (var phase in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
            {
                var painted = GlazeColor.Mix(fill, selected, phase);
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(painted));
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextSecondary.ContrastRatio(painted));
                Assert.IsGreaterThanOrEqualTo(3.0, marker.ContrastRatio(painted));
            }
        }
    }
}
