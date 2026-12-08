using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class DesktopLabelContrastTests
{
    private static readonly GlazeColor DarkInk = new(24, 19, 34);
    private static readonly GlazeColor LightInk = new(255, 252, 250);

    [TestMethod]
    public void TextRemainsAdaptiveOnDarkAndLightWallpaper()
    {
        var dark = new GlazeColor(48, 52, 60);
        var light = new GlazeColor(222, 222, 212);
        Assert.AreEqual(LightInk, DesktopLabelContrast.Resolve(new(dark, dark, dark), DarkInk, LightInk));
        Assert.AreEqual(DarkInk, DesktopLabelContrast.Resolve(new(light, light, light), DarkInk, LightInk));
    }

    [TestMethod]
    public void ABusyBackgroundUsesTextContrastWithoutCreatingAPlate()
    {
        foreach (var average in new[] { new GlazeColor(94, 92, 82), new GlazeColor(147, 149, 154) })
        {
            var behind = new GlassBackdrop(average, GlazeColor.Black, GlazeColor.White);
            var text = DesktopLabelContrast.Resolve(behind, DarkInk, LightInk);
            Assert.AreEqual(GlazeColor.OnAccent(average), text);
            Assert.IsGreaterThanOrEqualTo(4.5, text.ContrastRatio(average));
        }
    }

    [TestMethod]
    public void BrightPinstripeDoesNotReverseInkOnDarkWallpaper()
    {
        var pixels = new byte[35 * 4];
        for (var index = 0; index < 35; index++)
        {
            var gray = index < 3 ? (byte)255 : (byte)106;
            pixels[index * 4] = pixels[index * 4 + 1] = pixels[index * 4 + 2] = gray;
            pixels[index * 4 + 3] = 255;
        }

        Assert.AreEqual(LightInk, DesktopLabelContrast.ResolveSamples(pixels, DarkInk, LightInk));
    }

    [TestMethod]
    public void ScreenshotMidGraySelectsStrongEnoughInkWithoutBacking()
    {
        byte[] steamBackdrop = [139, 125, 117, 255];
        var ink = DesktopLabelContrast.ResolveSamples(steamBackdrop, DarkInk, LightInk);
        Assert.AreEqual(GlazeColor.Black, ink);
        Assert.IsGreaterThanOrEqualTo(4.5, ink.ContrastRatio(new(117, 125, 139)));
    }

    [TestMethod]
    public void UsesPureInkWhenTheThemeTintIsTooCloseToTheWallpaper()
    {
        var mid = new GlazeColor(119, 119, 119);
        var text = DesktopLabelContrast.Resolve(new(mid, mid, mid), new(80, 80, 80), new(169, 169, 169));
        Assert.AreEqual(GlazeColor.Black, text);
    }
}
