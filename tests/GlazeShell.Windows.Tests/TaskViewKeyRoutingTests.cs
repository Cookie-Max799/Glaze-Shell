using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class TaskViewKeyRoutingTests
{
    [TestMethod]
    public void PlainWinTabTriggersOnceAndOwnsTabReleaseAfterWindowsKey()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Trigger, route.OnTab(true, true, true, false));
        Assert.AreEqual(TaskViewKeyAction.Consume, route.OnTab(true, true, true, false));
        Assert.AreEqual(TaskViewKeyAction.Consume, route.OnTab(false, false, false, false));
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(true, true, false, false));
    }

    [TestMethod]
    public void ExtraModifierPreservesEntireTabPressEvenIfModifierIsReleasedFirst()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(true, true, true, true));
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(true, true, true, false));
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(false, true, true, false));
        Assert.AreEqual(TaskViewKeyAction.Trigger, route.OnTab(true, true, true, false));
    }

    [TestMethod]
    public void DisabledModeAndUnpairedReleaseArePassedThrough()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(false, true, true, false));
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(true, false, true, false));
        Assert.AreEqual(TaskViewKeyAction.Pass, route.OnTab(false, false, true, false));
    }
}
