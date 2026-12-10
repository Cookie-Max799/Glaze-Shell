using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class TooltipContrastTests
{
    [TestMethod]
    public void SameShellThemeUsesDifferentTooltipsOnLightAndDarkBackgrounds()
    {
        var shell = GlazePalette.Create(true, null, null, 90);
        var dark = new GlazeColor(24, 28, 36);
        var light = new GlazeColor(232, 235, 239);
        var darkBackdrop = new GlassBackdrop(dark, dark, dark);
        var lightBackdrop = new GlassBackdrop(light, light, light);

        var (darkTheme, darkOpacity) = TooltipContrast.Resolve(shell, null, null, darkBackdrop, 96);
        var (lightTheme, lightOpacity) = TooltipContrast.Resolve(shell, null, null, lightBackdrop, 96);

        Assert.IsFalse(darkTheme.IsLight);
        Assert.IsTrue(lightTheme.IsLight);
        Assert.IsGreaterThanOrEqualTo(4.5, darkTheme.TextPrimary.ContrastRatio(darkBackdrop.Under(darkTheme.Glass.WithAlpha(darkOpacity)).Average));
        Assert.IsGreaterThanOrEqualTo(4.5, lightTheme.TextPrimary.ContrastRatio(lightBackdrop.Under(lightTheme.Glass.WithAlpha(lightOpacity)).Average));
    }

    [TestMethod]
    public void MixedBackgroundRaisesOpacityWhenNecessary()
    {
        var shell = GlazePalette.Create(false, null, null, 90);
        var mixed = new GlassBackdrop(new GlazeColor(80, 80, 80), GlazeColor.Black, GlazeColor.White);
        var (theme, opacity) = TooltipContrast.Resolve(shell, null, null, mixed, 48);
        var composite = mixed.Under(theme.Glass.WithAlpha(opacity));

        Assert.IsGreaterThan((byte)48, opacity);
        Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(composite.Dark));
        Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(composite.Bright));
    }

    [TestMethod]
    public void WithoutScreenSampleUsesReadableOpaqueFallback()
    {
        var shell = GlazePalette.Create(false, null, null, 90);
        var (theme, opacity) = TooltipContrast.Resolve(shell, null, null, null, 48);
        Assert.AreEqual(byte.MaxValue, opacity);
        Assert.IsGreaterThanOrEqualTo(4.5, theme.TextPrimary.ContrastRatio(theme.Glass));
    }
}
