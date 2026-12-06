using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class GlazePaletteTests
{
    [TestMethod]
    public void GraySurfaceChoicesStayNeutralInBothThemes()
    {
        foreach (var light in new[] { true, false })
        {
            foreach (var id in new[] { "white", "silver", "gray", "charcoal", "black", "graphite", "stone" })
            {
                var theme = GlazePalette.Create(light, id, null);
                foreach (var color in new[] { theme.Background, theme.Surface, theme.Elevated, theme.Glass, theme.TextPrimary })
                {
                    Assert.AreEqual(color.R, color.G, id);
                    Assert.AreEqual(color.G, color.B, id);
                }
            }
        }
    }

    [TestMethod]
    public void InsetsFollowTheBackgroundEvenWhenTheAppThemeIsOpposite()
    {
        Assert.IsTrue(GlazePalette.UseLightInsets(false, 0.8));
        Assert.IsFalse(GlazePalette.UseLightInsets(true, 0.1));
        Assert.IsTrue(GlazePalette.UseLightInsets(true, null));
        Assert.IsFalse(GlazePalette.UseLightInsets(false, null));
    }

    [TestMethod]
    public void DesktopInsetChangesSurfaceAndTextTogetherAsTheBackdropChanges()
    {
        const string baseColor = "graphite";
        const string accent = "blue";
        var darkAppTheme = GlazePalette.Create(false, baseColor, accent);
        var lightBackdrop = GlazePalette.ResolveInsetTheme(darkAppTheme, baseColor, accent, 0.8);
        var darkBackdrop = GlazePalette.ResolveInsetTheme(darkAppTheme, baseColor, accent, 0.1);

        Assert.IsTrue(lightBackdrop.IsLight);
        Assert.IsFalse(darkBackdrop.IsLight);
        Assert.AreSame(darkAppTheme, GlazePalette.ResolveInsetTheme(darkAppTheme, baseColor, accent, null));
        Assert.IsGreaterThan(0.5, GlazePalette.InsetSurface(lightBackdrop).RelativeLuminance);
        Assert.IsLessThan(0.3, GlazePalette.InsetSurface(darkBackdrop).RelativeLuminance);
        foreach (var palette in new[] { lightBackdrop, darkBackdrop })
        {
            var fill = GlazePalette.InsetSurface(palette);
            Assert.AreEqual(byte.MaxValue, fill.A);
            Assert.IsGreaterThanOrEqualTo(4.5, palette.TextPrimary.ContrastRatio(fill));
            Assert.IsGreaterThanOrEqualTo(4.5, palette.TextSecondary.ContrastRatio(fill));
        }
    }

    [TestMethod]
    public void InsetTextHasContrastAcrossBaseColors()
    {
        foreach (var light in new[] { true, false })
        {
            foreach (var color in AccentPalette.All)
            {
                var theme = GlazePalette.Create(light, color.Id, null);
                var inset = GlazePalette.InsetSurface(theme);
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(inset));
                Assert.IsGreaterThanOrEqualTo(4.5, theme.TextSecondary.ContrastRatio(inset));
            }
        }
    }

    [TestMethod]
    public void ContrastRatioMatchesKnownReferenceValues()
    {
        Assert.IsGreaterThan(20.9, GlazeColor.Black.ContrastRatio(GlazeColor.White));
        Assert.AreEqual(1.0, GlazeColor.White.ContrastRatio(GlazeColor.White), 0.0001);
    }

    [TestMethod]
    public void ParseHexAcceptsRgbAndArgb()
    {
        var rgb = GlazeColor.ParseHex("#4C6FFF", GlazeColor.Black);
        var argb = GlazeColor.ParseHex("#804C6FFF", GlazeColor.Black);

        Assert.AreEqual(new GlazeColor(0x4C, 0x6F, 0xFF), rgb);
        Assert.AreEqual(new GlazeColor(0x4C, 0x6F, 0xFF, 0x80), argb);
        Assert.AreEqual(GlazeColor.Black, GlazeColor.ParseHex("not-a-color", GlazeColor.Black));
    }

    [TestMethod]
    public void OnAccentAlwaysReachesAa()
    {
        foreach (var accent in AccentPalette.All)
        {
            var color = GlazeColor.ParseHex(accent.Hex, GlazeColor.Black);
            var text = GlazePalette.OnAccent(color);

            Assert.IsGreaterThanOrEqualTo(
                4.5,
                text.ContrastRatio(color),
                $"{accent.Id}: text on accent is not readable.");
        }
    }

    [TestMethod]
    public void EveryBaseAndAccentCombinationKeepsTextReadable()
    {
        foreach (var light in new[] { true, false })
        {
            foreach (var baseColor in AccentPalette.All)
            {
                foreach (var accent in AccentPalette.All)
                {
                    var theme = GlazePalette.Create(light, baseColor.Id, accent.Id);
                    var surfaces = new[] { theme.Background, theme.Surface, theme.Elevated };
                    var mode = light ? "light" : "dark";
                    var label = $"{mode}, base={baseColor.Id}, accent={accent.Id}";

                    AssertContrast(theme.TextPrimary, surfaces, 7.0, $"Primary text: {label}");
                    AssertContrast(theme.TextSecondary, surfaces, 4.5, $"Secondary text: {label}");
                    AssertContrast(theme.TextMuted, surfaces, 4.5, $"Muted text: {label}");
                    AssertContrast(theme.AccentForeground, surfaces, 4.5, $"Accent foreground: {label}");
                }
            }
        }
    }

    [TestMethod]
    public void DefaultThemeKeepsTextReadable()
    {
        foreach (var light in new[] { true, false })
        {
            var theme = GlazePalette.Create(light, baseColorId: null, accentId: null);
            var surfaces = new[] { theme.Background, theme.Surface, theme.Elevated };
            var mode = light ? "light" : "dark";

            AssertContrast(theme.TextPrimary, surfaces, 7.0, $"Primary text: {mode}");
            AssertContrast(theme.TextSecondary, surfaces, 4.5, $"Secondary text: {mode}");
            AssertContrast(theme.TextMuted, surfaces, 4.5, $"Muted text: {mode}");
            AssertContrast(theme.AccentForeground, surfaces, 4.5, $"Accent foreground: {mode}");
        }
    }

    /// <summary>
    /// Проверяет, что выбранная прозрачность влияет только на альфа-канал стекла, а цвет
    /// и читаемость непрозрачных поверхностей остаются прежними.
    /// </summary>
    [TestMethod]
    public void GlassTransparencyChangesOnlyTheGlassAlpha()
    {
        foreach (var light in new[] { true, false })
        {
            var opaque = GlazePalette.Create(light, baseColorId: null, accentId: null, glassTransparency: 0);
            var defaults = GlazePalette.Create(light, baseColorId: null, accentId: null);
            var translucent = GlazePalette.Create(light, baseColorId: null, accentId: null, glassTransparency: 60);

            Assert.AreEqual(0xFF, opaque.Glass.A, "0 % transparency must be opaque.");
            Assert.AreEqual(
                GlazePalette.GlassAlphaFor(GlazePalette.DefaultTransparency),
                defaults.Glass.A,
                "The default transparency must match the DESIGN glass alpha.");
            Assert.IsLessThan(defaults.Glass.A, translucent.Glass.A, "More transparency must lower the alpha.");

            Assert.AreEqual(opaque.Glass.R, translucent.Glass.R, "Glass colour must not change.");
            Assert.AreEqual(defaults.Background, opaque.Background, "Surfaces must not depend on the glass alpha.");
            Assert.AreEqual(defaults.TextPrimary, translucent.TextPrimary, "Text must not depend on the glass alpha.");
        }
    }

    [TestMethod]
    public void GlassTransparencyIsClampedToTheAllowedRange()
    {
        var tooTransparent = GlazePalette.Create(light: true, baseColorId: null, accentId: null, glassTransparency: 500);
        var negative = GlazePalette.Create(light: true, baseColorId: null, accentId: null, glassTransparency: -40);

        Assert.AreEqual(
            GlazePalette.GlassAlphaFor(GlazePalette.MaxTransparency),
            tooTransparent.Glass.A);
        Assert.AreEqual(0xFF, negative.Glass.A);
    }

    /// <summary>
    /// Всплывающие панели верхней полосы следуют за ползунком, но не становятся
    /// прозрачнее 70 %: иначе их содержимое теряется на пёстром рабочем столе.
    /// </summary>
    [TestMethod]
    public void OverlayAlphaFollowsTheBarButStopsAtTheSeventyPercentLimit()
    {
        Assert.AreEqual(0xFF, GlazePalette.OverlayAlphaFor(0));
        Assert.AreEqual(
            GlazePalette.GlassAlphaFor(40),
            GlazePalette.OverlayAlphaFor(40));
        Assert.AreEqual(
            GlazePalette.GlassAlphaFor(GlazePalette.OverlayMaxTransparency),
            GlazePalette.OverlayAlphaFor(GlazePalette.OverlayMaxTransparency));
        Assert.AreEqual(
            GlazePalette.GlassAlphaFor(GlazePalette.OverlayMaxTransparency),
            GlazePalette.OverlayAlphaFor(GlazePalette.MaxTransparency));
    }

    [TestMethod]
    public void SurfacesKeepThemeLightness()    {
        foreach (var baseColor in AccentPalette.All)
        {
            var light = GlazePalette.Create(light: true, baseColor.Id, accentId: null);
            Assert.IsGreaterThanOrEqualTo(0.64, light.Background.RelativeLuminance, $"Light background: {baseColor.Id}");
            Assert.IsGreaterThanOrEqualTo(0.70, light.Surface.RelativeLuminance, $"Light surface: {baseColor.Id}");
            Assert.IsGreaterThanOrEqualTo(0.66, light.Elevated.RelativeLuminance, $"Light elevated: {baseColor.Id}");

            var dark = GlazePalette.Create(light: false, baseColor.Id, accentId: null);
            Assert.IsLessThanOrEqualTo(0.07, dark.Background.RelativeLuminance, $"Dark background: {baseColor.Id}");
            Assert.IsLessThanOrEqualTo(0.08, dark.Surface.RelativeLuminance, $"Dark surface: {baseColor.Id}");
            Assert.IsLessThanOrEqualTo(0.10, dark.Elevated.RelativeLuminance, $"Dark elevated: {baseColor.Id}");
        }
    }

    /// <summary>
    /// Плашки внутри верхней панели остаются подложкой под подписями при любой прозрачности:
    /// на предельном ползунке они не растворяются в полосе, иначе текст теряется на обоях.
    /// Сама полоса при этом сохраняет выбранную прозрачность.
    /// </summary>
    [TestMethod]
    public void PillsKeepAReadableBackingAtTheTransparencyLimit()
    {
        Assert.AreEqual(255, GlazePalette.SurfaceAlphaFor(0));
        Assert.AreEqual(GlazePalette.SurfaceAlphaFloor, GlazePalette.SurfaceAlphaFor(GlazePalette.MaxTransparency));
        Assert.IsGreaterThan(
            GlazePalette.SurfaceAlphaFor(GlazePalette.MaxTransparency),
            GlazePalette.SurfaceAlphaFor(20),
            "Pills must still follow the slider below the floor.");
        Assert.AreEqual(
            (byte)Math.Round(255 * (1 - (0.9 * GlazePalette.DefaultTransparency / 100.0))),
            GlazePalette.SurfaceAlphaFor(GlazePalette.DefaultTransparency),
            "The floor must not affect the usual range.");
    }

    /// <summary>
    /// Светлота стекла считается по реальному просвечиванию обоев: ползунок прозрачности
    /// не ограничивается, поэтому на светлом рабочем столе тёмная тема получает светлую
    /// панель и тёмные подписи, а на тёмном — тёмную панель и светлые подписи.
    /// </summary>
    [TestMethod]
    public void GlassLightnessFollowsTheWallpaperAtHighTransparency()
    {
        var dark = GlazePalette.Create(light: false, baseColorId: null, accentId: null, glassTransparency: 0);
        var light = GlazePalette.Create(light: true, baseColorId: null, accentId: null, glassTransparency: 0);

        const double lightWallpaper = 0.31;
        const double darkWallpaper = 0.02;

        Assert.IsTrue(
            GlazePalette.GlassIsLight(dark, GlazePalette.MaxTransparency, lightWallpaper),
            "Dark theme over a light wallpaper must switch to dark captions.");
        Assert.IsFalse(
            GlazePalette.GlassIsLight(dark, GlazePalette.MaxTransparency, darkWallpaper),
            "Dark theme over a dark wallpaper keeps light captions.");
        Assert.IsTrue(
            GlazePalette.GlassIsLight(light, GlazePalette.MaxTransparency, darkWallpaper),
            "Light theme over a dark wallpaper stays light because its own glass is light.");
        Assert.IsFalse(
            GlazePalette.GlassIsLight(dark, 0, lightWallpaper),
            "An opaque panel does not depend on the wallpaper.");
    }

    [TestMethod]
    public void AdaptiveGlassUsesOpposingTextOnBothBackgrounds()
    {
        var dark = GlazePalette.Create(false, null, null, 0);
        var light = GlazePalette.Create(true, null, null, 0);

        Assert.IsTrue(GlazePalette.ResolveGlassTextTheme(dark, null, null, 90, 0.95).IsLight);
        Assert.IsFalse(GlazePalette.ResolveGlassTextTheme(light, null, null, 90, 0.01, tintFollowsBackground: true).IsLight);
        Assert.IsFalse(GlazePalette.ResolveGlassTextTheme(dark, null, null, 0, 0.95).IsLight);
        Assert.IsTrue(GlazePalette.ResolveGlassTextTheme(dark, null, null, 0, 0.95, tintFollowsBackground: true).IsLight);
        Assert.AreEqual(light, GlazePalette.ResolveGlassTextTheme(light, null, null, 90, double.NaN));
    }

    [TestMethod]
    public void AdaptiveGlassKeepsSmallLabelsReadableAcrossMidtones()
    {
        foreach (var light in new[] { false, true })
        foreach (var wallpaper in Enumerable.Range(0, 101).Select(value => value / 100.0))
        {
            var theme = GlazePalette.Create(light, "purple", "purple", 0);
            var resolved = GlazePalette.ResolveGlassTextTheme(theme, "purple", "purple", 90, wallpaper);
            var effective = (0.81 * wallpaper) + (0.19 * theme.Glass.RelativeLuminance);
            foreach (var color in new[] { resolved.TextPrimary, resolved.TextSecondary, resolved.TextMuted, resolved.AccentForeground })
            {
                var foreground = color.RelativeLuminance;
                var ratio = (Math.Max(effective, foreground) + 0.05) / (Math.Min(effective, foreground) + 0.05);
                Assert.IsGreaterThanOrEqualTo(4.5, ratio, $"Theme {light}, wallpaper {wallpaper}");
            }
        }
    }

    [TestMethod]
    public void ReadingSurfacePairsItsMaterialAndForegroundOverBlackAndWhite()
    {
        foreach (var light in new[] { false, true })
        foreach (var baseColor in AccentPalette.All)
        foreach (var measured in new double?[] { null, 0.06, 0.50, 0.94 })
        {
            var theme = GlazePalette.Create(light, baseColor.Id, baseColor.Id, 0);
            var (readable, opacity) = GlazePalette.ResolveReadingSurface(theme, 26, measured, compactPopup: true);
            var luminance = measured is { } value ? Math.Clamp(value + (light ? -0.24 : 0.24), 0, 1) : (light ? 0 : 1);
            var srgb = luminance <= 0.0031308 ? 12.92 * luminance : (1.055 * Math.Pow(luminance, 1 / 2.4)) - 0.055;
            var channel = (byte)Math.Round(srgb * 255);
            var composited = GlazeColor.Mix(new GlazeColor(channel, channel, channel), readable.Glass, opacity / 255.0);
            Assert.IsGreaterThanOrEqualTo((byte)102, opacity);
            Assert.IsLessThan(byte.MaxValue, opacity);
            foreach (var foreground in new[] { readable.TextPrimary, readable.TextSecondary, readable.TextMuted, readable.AccentForeground })
                Assert.IsGreaterThanOrEqualTo(4.5, foreground.ContrastRatio(composited), $"{baseColor.Id}, {light}, {measured}");
        }
    }

    [TestMethod]
    public void StartDoesNotAddDensityOnAConsistentDarkBackdrop()
    {
        var theme = GlazePalette.Create(false, null, null, 0);
        var (_, opacity) = GlazePalette.ResolveReadingSurface(theme, 26, 0.0, compactPopup: false);
        Assert.IsLessThan((byte)102, opacity);
    }

    private static void AssertContrast(
        GlazeColor foreground,
        IReadOnlyList<GlazeColor> backgrounds,
        double minimum,
        string message)
    {
        foreach (var background in backgrounds)
        {
            Assert.IsGreaterThanOrEqualTo(minimum, foreground.ContrastRatio(background), message);
        }
    }
}
