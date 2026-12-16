using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class DockContrastTests
{
    [TestMethod]
    public void ShelfEdgeFollowsDockOpacityWithoutBecomingAnOpaqueOverlay()
    {
        Assert.AreEqual((byte)0, DockContrast.ShelfEdgeOpacity(0, false));
        Assert.AreEqual((byte)26, DockContrast.ShelfEdgeOpacity(26, false));
        Assert.AreEqual((byte)36, DockContrast.ShelfEdgeOpacity(117, false));
        Assert.AreEqual((byte)36, DockContrast.ShelfEdgeOpacity(255, false));
        Assert.AreEqual(byte.MaxValue, DockContrast.ShelfEdgeOpacity(26, true));
    }

    [TestMethod]
    public void AdjacentTonesDoNotFlipDockAtEverySample()
    {
        Assert.IsFalse(DockContrast.UseLightColors(0.31, false));
        Assert.IsTrue(DockContrast.UseLightColors(0.28, true));
        Assert.IsTrue(DockContrast.UseLightColors(0.80, false));
        Assert.IsFalse(DockContrast.UseLightColors(0.07, true));
    }

    [TestMethod]
    public void TooltipsAndFocusStayReadableForAllDockPalettes()
    {
        foreach (var light in new[] { false, true })
        foreach (var tint in AccentPalette.All)
        foreach (var accent in AccentPalette.All)
        {
            var theme = GlazePalette.Create(light, tint.Id, accent.Id, 0);
            var colors = DockContrast.Resolve(theme);
            var reference = light ? new GlazeColor(186, 186, 186) : new GlazeColor(85, 85, 85);
            Assert.AreEqual(light, colors.Tint.RelativeLuminance >= 0.30);
            Assert.IsGreaterThanOrEqualTo(4.5, colors.TipText.ContrastRatio(colors.TipFill));
            Assert.IsGreaterThanOrEqualTo(3.0, colors.Focus.ContrastRatio(colors.TipFill));
            Assert.IsGreaterThanOrEqualTo(3.0, colors.Focus.ContrastRatio(reference));
        }
    }
}
