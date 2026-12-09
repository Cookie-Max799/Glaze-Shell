using GlazeShell.Core.Theming;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class NativePillCaptionTests
{
    [TestMethod]
    public void CaptionUsesCenteredTextAndTransparentRoundedCornersAtDesktopDpi()
    {
        var standard = NativePillCaption.Create("Переместить в корзину", 1,
            new GlazeColor(34, 34, 34), new GlazeColor(255, 255, 255));
        var scaled = NativePillCaption.Create("Переместить в корзину", 1.5,
            new GlazeColor(34, 34, 34), new GlazeColor(255, 255, 255));
        Assert.IsNotNull(standard);
        Assert.IsNotNull(scaled);
        Assert.IsGreaterThan(standard.Width, scaled.Width);
        Assert.AreEqual(0, standard.Pixels[3]);
        var min = standard.Width;
        var max = 0;
        for (var y = 0; y < standard.Height; y++)
        for (var x = 0; x < standard.Width; x++)
        {
            if (standard.Pixels[(y * standard.Width + x) * 4] < 120) continue;
            min = Math.Min(min, x);
            max = Math.Max(max, x);
        }
        Assert.IsGreaterThan(min, max);
        Assert.IsLessThanOrEqualTo(4, Math.Abs(min - (standard.Width - 1 - max)));
    }
}