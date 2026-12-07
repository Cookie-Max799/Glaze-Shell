using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class TaskViewKeyRoutingTests
{
    [TestMethod]
    public void PlainWinTabTriggersOnceAndOwnsTabReleaseAfterWindowsKey()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Toggle, Press(route, win: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Press(route, win: true, usedWin: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.Pass, Press(route));
    }

    [TestMethod]
    public void ExtraModifierPreservesEntireTabPressEvenIfModifierIsReleasedFirst()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Pass, Press(route, win: true, shift: true));
        Assert.AreEqual(TaskViewKeyAction.Pass, Press(route, win: true));
        Assert.AreEqual(TaskViewKeyAction.Pass, Release(route));
        Assert.AreEqual(TaskViewKeyAction.Toggle, Press(route, win: true));
    }

    [TestMethod]
    public void HoldingWindowsAndPressingTabAgainNavigatesTheOpenOverview()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Toggle, Press(route, win: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.SelectNext, Press(route, win: true, usedWin: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.SelectPrevious, Press(route, win: true, usedWin: true, shift: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.Toggle, Press(route, win: true, focused: true));
    }

    [TestMethod]
    public void PlainTabNavigatesOnlyWhenTheOverviewOwnsTheKeyboard()
    {
        var route = new TaskViewKeyRouting();
        Assert.AreEqual(TaskViewKeyAction.Pass, Release(route));
        Assert.AreEqual(TaskViewKeyAction.Pass, Press(route));
        Assert.AreEqual(TaskViewKeyAction.Pass, Release(route));
        Assert.AreEqual(TaskViewKeyAction.SelectNext, Press(route, focused: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.SelectPrevious, Press(route, focused: true, shift: true));
        Assert.AreEqual(TaskViewKeyAction.Consume, Release(route));
        Assert.AreEqual(TaskViewKeyAction.Pass, Press(route, focused: true, ctrlOrAlt: true));
    }

    private static TaskViewKeyAction Press(TaskViewKeyRouting route, bool win = false, bool usedWin = false,
        bool focused = false, bool ctrlOrAlt = false, bool shift = false) =>
        route.OnTab(true, win, usedWin, focused, ctrlOrAlt, shift);

    private static TaskViewKeyAction Release(TaskViewKeyRouting route) =>
        route.OnTab(false, false, false, false, false, false);
}
