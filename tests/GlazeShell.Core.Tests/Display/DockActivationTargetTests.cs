using GlazeShell.Core.Display;
using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockActivationTargetTests
{
    [TestMethod]
    public void FreshForegroundWinsOverPreviouslyActiveWindow()
    {
        var old = new WindowInfo("old", "Old", 1, state: WindowState.Normal);
        var foreground = new WindowInfo("now", "Now", 1, state: WindowState.Maximized, isForeground: true);
        Assert.AreEqual(foreground, DockActivationTarget.Resolve([old, foreground], old.Id));
    }

    [TestMethod]
    public void LiveForegroundWinsEvenWhenTheSnapshotMarksTheWrongSibling()
    {
        var stale = new WindowInfo("stale", "Old", 1, state: WindowState.Normal, isForeground: true);
        var active = new WindowInfo("active", "Current", 1, state: WindowState.Normal);
        Assert.AreEqual(active, DockActivationTarget.Resolve([stale, active], stale.Id, active.Id));
    }

    [TestMethod]
    [DataRow("origin", false, true)]
    [DataRow("target", false, true)]
    [DataRow(null, false, true)]
    [DataRow("other", true, true)]
    [DataRow("other", false, false)]
    public void RetryDoesNotStealFocusAfterTheUserMovesOn(string? foreground, bool sameInput, bool expected) =>
        Assert.AreEqual(expected, DockActivationTarget.MayContinue("origin", foreground, "target", sameInput));

    [TestMethod]
    public void AClosedCachedWindowFallsBackToAnOpenSibling()
    {
        var minimized = new WindowInfo("min", "Minimized", 1, state: WindowState.Minimized);
        var visible = new WindowInfo("visible", "Visible", 1, state: WindowState.Normal);
        Assert.AreEqual(visible, DockActivationTarget.Resolve([minimized, visible], "stale"));
    }

    [TestMethod]
    public void AMinimizedTargetCanBeSelectedForRestoration()
    {
        var minimized = new WindowInfo("min", "Minimized", 1, state: WindowState.Minimized);
        Assert.AreEqual(minimized, DockActivationTarget.Resolve([minimized], minimized.Id));
    }

    [TestMethod]
    public void NoLiveWindowsLeavesTheLaunchPathAvailable()
    {
        Assert.IsNull(DockActivationTarget.Resolve([], "stale"));
    }
}
