using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockTransitionVisibilityTests
{
    [TestMethod]
    public void ClickHoldsBeforeDuringAndAfterAnimationThenTucksForLandedWindow()
    {
        var state = new DockTransitionVisibility();
        state.Begin();
        Assert.IsTrue(state.IsHolding(0, false));
        Assert.IsFalse(state.ShouldTuck(80, true, 0, false, out _));
        state.End(100);
        Assert.IsTrue(state.IsHolding(279, false));
        Assert.IsFalse(state.ShouldTuck(290, true, 17, true, out _));
        Assert.IsTrue(state.ShouldTuck(300, false, 17, true, out var justTucked));
        Assert.IsTrue(justTucked);
        Assert.IsTrue(state.ShouldTuck(360, false, 17, true, out justTucked));
        Assert.IsFalse(justTucked);
    }

    [TestMethod]
    public void FullscreenLandingTucksDuringGestureWithoutWaitingAndDoesNotReTuckTheSameFrame()
    {
        var state = new DockTransitionVisibility();
        state.Begin();
        Assert.IsFalse(state.ObserveCoveringWindow(3, false));
        Assert.IsTrue(state.ObserveCoveringWindow(17, true));
        Assert.IsTrue(state.ShouldTuck(80, true, 17, true, out _));
        state.End(100);
        Assert.IsTrue(state.ShouldTuck(280, false, 17, true, out var repeatedTuck));
        Assert.IsFalse(repeatedTuck);
        state.RevealExplicitly();
        Assert.IsFalse(state.ObserveCoveringWindow(17, true));
        Assert.IsFalse(state.ShouldTuck(300, false, 17, true, out _));
        Assert.IsTrue(state.ObserveCoveringWindow(18, true));
        Assert.IsFalse(state.ObserveCoveringWindow(0, false));
        Assert.IsFalse(state.ObserveCoveringWindow(18, true));
        Assert.IsFalse(state.ObserveCoveringWindow(18, false));
        Assert.IsFalse(state.ShouldTuck(340, false, 18, true, out _));
    }

    [TestMethod]
    public void ClosingToDesktopKeepsDockAvailableWhileAnotherApplicationTucksIt()
    {
        var state = new DockTransitionVisibility();
        state.Settle(100);
        Assert.IsFalse(state.ShouldTuck(300, false, 3, false, out _));
        state.Settle(400);
        Assert.IsTrue(state.ShouldTuck(600, false, 27, true, out _));
        Assert.IsFalse(state.ShouldTuck(610, false, 3, false, out _));
    }

    [TestMethod]
    public void ATransientOcclusionDoesNotReverseTheDockButDraggingStaysImmediate()
    {
        var state = new DockTransitionVisibility();
        Assert.IsFalse(state.ObserveOcclusion(false, 0, false));
        Assert.IsFalse(state.ObserveOcclusion(true, 15, false));
        Assert.IsFalse(state.ObserveOcclusion(false, 70, false));
        Assert.IsFalse(state.ObserveOcclusion(true, 100, false));
        Assert.IsTrue(state.ObserveOcclusion(true, 215, false));
        Assert.IsFalse(state.ObserveOcclusion(false, 220, true));
    }

    [TestMethod]
    public void LaterManualRevealOverridesAutomaticTuckAndOverlappingClicksHoldTogether()
    {
        var state = new DockTransitionVisibility();
        state.Begin();
        state.Begin();
        state.End(100);
        Assert.IsTrue(state.IsHolding(1000, false));
        state.End(1010);
        Assert.IsTrue(state.ShouldTuck(1200, false, 30, true, out _));
        state.RevealExplicitly();
        Assert.IsFalse(state.ShouldTuck(1210, false, 30, true, out _));
    }
}
