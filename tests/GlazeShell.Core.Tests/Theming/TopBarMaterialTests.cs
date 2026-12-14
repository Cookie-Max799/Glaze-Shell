using GlazeShell.Core.Theming;

namespace GlazeShell.Core.Tests.Theming;

[TestClass]
public sealed class TopBarMaterialTests
{
    [TestMethod]
    public void MatteHasObservableHeadroomEvenOverMixedBackgrounds()
    {
        foreach (var light in new[] { true, false })
        {
            var theme = GlazePalette.Create(light, null, null);
            var clear = TopBarMaterial.Backing(theme, 90, matte: false, hasGlass: true);
            var matte = TopBarMaterial.Backing(theme, 90, matte: true, hasGlass: true);
            Assert.AreEqual(GlazePalette.GlassAlphaFor(90), clear.A);
            Assert.AreEqual((byte)117, matte.A);
            Assert.AreEqual(clear.WithAlpha(255), matte.WithAlpha(255));
            Assert.AreEqual(byte.MaxValue, TopBarMaterial.Backing(theme, 90, matte: true, hasGlass: false).A);
        }
    }

    [TestMethod]
    public void LightAndDarkSettleButNeutralSamplesDoNotOscillate()
    {
        Assert.IsTrue(TopBarMaterial.PickLight(false, false, 0.82));
        Assert.IsFalse(TopBarMaterial.PickLight(true, true, 0.07));
        Assert.IsFalse(TopBarMaterial.PickLight(true, false, 0.32));
        Assert.IsTrue(TopBarMaterial.PickLight(false, true, 0.27));
        Assert.IsTrue(TopBarMaterial.PickLight(false, true, null));
    }
}
