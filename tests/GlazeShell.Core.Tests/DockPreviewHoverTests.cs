using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockPreviewHoverTests
{
    [TestMethod]
    public void RequiresSteadyHoverAndStartsOverOnAdjacentTile()
    {
        var hover = new DockPreviewHover();
        Assert.IsNull(hover.Observe("a", false, 0));
        Assert.IsNull(hover.Observe("b", false, 435));
        Assert.IsNull(hover.Observe("b", false, 874));
        Assert.AreEqual("b", hover.Observe("b", false, 875));
    }

    [TestMethod]
    public void BridgesGapToPopupButDismissesWhenLeavingBothSurfaces()
    {
        var hover = new DockPreviewHover();
        _ = hover.Observe("a", false, 0);
        Assert.AreEqual("a", hover.Observe("a", false, 440));
        Assert.AreEqual("a", hover.Observe(null, false, 500));
        Assert.AreEqual("a", hover.Observe(null, true, 580));
        Assert.AreEqual("a", hover.Observe(null, false, 744));
        Assert.IsNull(hover.Observe(null, false, 745));
    }

    [TestMethod]
    public void InputCancellationDoesNotReopenUntilFreshDwell()
    {
        var hover = new DockPreviewHover();
        _ = hover.Observe("a", false, 0);
        Assert.AreEqual("a", hover.Observe("a", false, 440));
        hover.Reset();
        Assert.IsNull(hover.Observe("a", false, 900));
        Assert.IsNull(hover.Observe("a", false, 1339));
    }
}
