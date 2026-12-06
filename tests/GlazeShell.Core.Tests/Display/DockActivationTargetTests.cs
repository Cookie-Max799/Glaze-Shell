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
