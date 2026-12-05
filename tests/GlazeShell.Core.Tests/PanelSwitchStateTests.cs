using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class PanelSwitchStateTests
{
    [TestMethod]
    public void SelectingAnApplicationNeverAutomaticallyReopensPanels()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.Begin();
        state.End(dismiss: true, pointerAtEdge: true);
        state.FinishActivation(succeeded: true);

        foreach (var sample in new[] { 120, 280, 400, 600, 1500, 4000, 8000 })
        {
            now = sample;
            Assert.IsTrue(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
        }

        Assert.IsTrue(state.Closing);
    }

    [TestMethod]
    public void FreshEdgeApproachWorksAfterFocusSettlesEvenIfPointerStartedAtEdge()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.End(dismiss: true, pointerAtEdge: true);
        state.FinishActivation(succeeded: true);

        now = 1500;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
        now = 1550;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 0));
        now = 1600;
        Assert.IsFalse(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
    }

    [TestMethod]
    public void EdgeEntryDuringCommitWaitsUntilTheHandoffSettles()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.End(dismiss: true, pointerAtEdge: true);
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 0));
        now = 200;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
        now = 280;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
        now = 420;
        state.FinishActivation(succeeded: true);
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
        now = 540;
        Assert.IsFalse(state.ShouldStayHidden(overHotZone: true, desktopForeground: 0));
    }

    [TestMethod]
    public void OnlyStableDesktopForegroundAutomaticallyRestoresPanels()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.End(dismiss: true);
        now = 500;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 2));
        state.FinishActivation(succeeded: true);
        now = 620;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 0));
        foreach (var sample in new[] { 700, 800, 900, 949 })
        {
            now = sample;
            Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 2));
        }

        now = 950;
        Assert.IsFalse(state.ShouldStayHidden(overHotZone: false, desktopForeground: 2));
    }

    [TestMethod]
    public void CancelRestoresOrdinaryPolicyAndGapsDoNotCountAsStableDesktop()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.Begin();
        state.End(dismiss: false);
        Assert.IsFalse(state.Pending);
        Assert.IsFalse(state.Closing);

        state.End(dismiss: true);
        state.FinishActivation(succeeded: false);
        now = 600;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 2));
        now = 910;
        Assert.IsTrue(state.ShouldStayHidden(overHotZone: false, desktopForeground: 2));
    }

    [TestMethod]
    public void ANewWindowDragCanOnlyInterruptAfterTheSwitchSettles()
    {
        long now = 0;
        var state = new PanelSwitchState(() => now);
        state.End(dismiss: true);
        now = 400;
        Assert.IsFalse(state.TryAllowWindowMove());
        state.FinishActivation(succeeded: true);
        now = 500;
        Assert.IsFalse(state.TryAllowWindowMove());
        now = 520;
        Assert.IsTrue(state.TryAllowWindowMove());
        Assert.IsFalse(state.Closing);
    }

    [TestMethod]
    public void EdgeRevealAfterManualHideRequiresFreshEntryOnlyWhenPointerWasThere()
    {
        var edge = new PanelEdgeReveal();
        edge.Reset(pointerAtEdge: true);
        Assert.IsFalse(edge.Observe(pointerAtEdge: true));
        Assert.IsFalse(edge.Observe(pointerAtEdge: null));
        Assert.IsFalse(edge.Observe(pointerAtEdge: true));
        Assert.IsFalse(edge.Observe(pointerAtEdge: false));
        Assert.IsTrue(edge.Observe(pointerAtEdge: true));

        edge.Reset(pointerAtEdge: false);
        Assert.IsTrue(edge.Observe(pointerAtEdge: true));
    }

    [TestMethod]
    public void ScaledEdgeContainsTheWholeMonitorWidthAndExcludesTheNextMonitor()
    {
        var zone = PanelEdgeReveal.ZonePixels(1.5);
        Assert.AreEqual(8, zone);

        Assert.IsTrue(PanelEdgeReveal.ContainsHorizontalEdge(-1919, 1072, -1920, 1920, 1080, bottom: true, zone));
        Assert.IsFalse(PanelEdgeReveal.ContainsHorizontalEdge(-1919, 1080, -1920, 1920, 1080, bottom: true, zone));
        Assert.IsFalse(PanelEdgeReveal.ContainsHorizontalEdge(0, 1079, -1920, 1920, 1080, bottom: true, zone));
        Assert.IsTrue(PanelEdgeReveal.ContainsHorizontalEdge(-2, -1073, -1920, 1920, -1080, bottom: false, zone));
        Assert.IsFalse(PanelEdgeReveal.ContainsHorizontalEdge(-2, -1072, -1920, 1920, -1080, bottom: false, zone));
    }
}
