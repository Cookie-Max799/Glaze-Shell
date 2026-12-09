using GlazeShell.Core.Models;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockFileHoverTests
{
    [TestMethod]
    public void CrossingOtherTilesDoesNotActivateAnApplication()
    {
        var hover = new DockFileHover();
        Assert.IsFalse(hover.Observe("one", 0));
        Assert.IsFalse(hover.Observe("two", 350));
        Assert.IsFalse(hover.Observe("two", 650));
        Assert.IsTrue(hover.Observe("two", 770));
        Assert.IsFalse(hover.Observe("two", 1300));
    }

    [TestMethod]
    public void AbandonedWindowChooserCanBeOpenedAgainDuringTheSameDrag()
    {
        var hover = new DockFileHover();
        Assert.IsFalse(hover.Observe("tile", 0));
        Assert.IsTrue(hover.Observe("tile", 500));
        Assert.IsFalse(hover.Observe(null, 550));
        hover.Rearm("tile");
        Assert.IsFalse(hover.Observe("tile", 600));
        Assert.IsFalse(hover.Observe("tile", 900));
        Assert.IsTrue(hover.Observe("tile", 1050));
    }

    [TestMethod]
    public void HoverReflowDoesNotGiveTheNextVisibleTileThePreviousTilesDwell()
    {
        var hover = new DockFileHover();
        Assert.IsFalse(hover.Observe("previous", 0));
        Assert.IsFalse(hover.Observe("next", 380));
        Assert.IsFalse(hover.Observe("next", 420));
        Assert.IsFalse(hover.Observe(null, 460));
        Assert.IsFalse(hover.Observe("next", 470));
        Assert.IsFalse(hover.Observe("next", 889));
        Assert.IsTrue(hover.Observe("next", 890));
        Assert.IsFalse(hover.Observe("next", 1320));
    }

    [TestMethod]
    public void RecycledHandleOrDifferentWindowCannotSubstituteTheChosenDropTarget()
    {
        var selected = new WindowInfo("456", "Window B", 10);
        var other = new WindowInfo("123", "Window A", 10);
        var replaced = new WindowInfo("456", "Different process", 20);
        Assert.IsFalse(DockFileHover.MatchesWindow([other, replaced], selected));
        Assert.IsTrue(DockFileHover.MatchesWindow([other, new WindowInfo("456", "Window B renamed", 10)], selected));
    }

    [TestMethod]
    public void ChoosingAPreviewRequiresItsOwnDeliberateHold()
    {
        var hover = new DockFileHover();
        Assert.IsFalse(hover.Observe("first-window", 0));
        Assert.IsFalse(hover.Observe("second-window", 320));
        Assert.IsFalse(hover.Observe("second-window", 500));
        Assert.IsTrue(hover.Observe("second-window", 750));
    }

    [TestMethod]
    public void LeavingAndReenteringDoesNotToggleTheSameTargetDuringOneDrag()
    {
        var hover = new DockFileHover();
        Assert.IsFalse(hover.Observe("one", 0));
        Assert.IsTrue(hover.Observe("one", 500));
        Assert.IsFalse(hover.Observe(null, 550));
        Assert.IsFalse(hover.Observe("one", 600));
        Assert.IsFalse(hover.Observe("one", 1500));
        hover.Reset();
        Assert.IsFalse(hover.Observe("one", 1600));
        Assert.IsTrue(hover.Observe("one", 2100));
    }
}
