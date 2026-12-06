using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class SearchPopupPlacementTests
{
    [TestMethod]
    public void AnchorDoesNotShiftWhenResultsAppearOrDisappear()
    {
        var waiting = SearchPopupPlacement.Resolve(1280, 900, 30, 8, 0);
        var results = SearchPopupPlacement.Resolve(1280, 900, 30, 8, 8);
        Assert.AreEqual(38.0, waiting.Top);
        Assert.AreEqual(waiting.Top, results.Top);
        Assert.AreEqual(440.0, results.Width);
        Assert.AreEqual(waiting.Width, results.Width);
        Assert.IsGreaterThan(waiting.Height, results.Height);
    }

    [TestMethod]
    public void WidthAndHeightFitShortNarrowDisplays()
    {
        var result = SearchPopupPlacement.Resolve(300, 240, 30, 8, 30);
        Assert.AreEqual(276.0, result.Width);
        Assert.AreEqual(190.0, result.Height);
        Assert.AreEqual(228.0, result.Top + result.Height);
    }
}
