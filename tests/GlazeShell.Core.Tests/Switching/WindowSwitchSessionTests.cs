using GlazeShell.Core.Switching;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GlazeShell.Core.Tests.Switching;

[TestClass]
public sealed class WindowSwitchSessionTests
{
    [TestMethod]
    public void WindowVisitsCountRealForegroundChangesNotDuplicateEventsOrRankingTouches()
    {
        var order = new RecentWindowOrder();
        order.ObserveForeground(1, 10);
        order.ObserveForeground(1, 10);
        order.ObserveForeground(2, 20);
        order.ObserveForeground(1, 10);
        order.Touch(2);
        var windows = order.Order([new(1, "First", false, ProcessId: 10), new(2, "Second", false, ProcessId: 20)]);
        Assert.AreEqual(1, windows[0].RecentActivationCount);
        Assert.AreEqual(2, windows[1].RecentActivationCount);
        var reused = order.Order([new(1, "New", false, ProcessId: 99)]);
        Assert.AreEqual(0, reused[0].RecentActivationCount);
    }

    [TestMethod]
    [DataRow(false, 2L)]
    [DataRow(true, 3L)]
    public void InitialSelectionMovesBetweenIndividualWindows(bool backwards, long expected)
    {
        SwitchableWindow[] windows =
        [
            new(1, "Документ", false, "editor.exe"),
            new(2, "Документ", false, "editor.exe"),
            new(3, "Браузер", false),
        ];

        var session = new WindowSwitchSession(windows, foreground: 1, backwards);

        Assert.AreEqual(expected, session.Selected?.Handle);
    }

    [TestMethod]
    [DataRow(2L, 2L)]
    [DataRow(0L, 1L)]
    public void PersistentOverviewStartsWithTheForegroundOrFirstWindow(long foreground, long expected)
    {
        var session = new WindowSwitchSession([new(1, "Первое", false), new(2, "Второе", false)],
            foreground, backwards: false, advanceFromForeground: false);

        Assert.AreEqual(expected, session.Selected?.Handle);
    }

    [TestMethod]
    public void RecentOrderTracksEachHandleAndKeepsUnrankedWindowsInSnapshotOrder()
    {
        var order = new RecentWindowOrder();
        SwitchableWindow[] windows = [new(1, "Первое", false), new(2, "Второе", false), new(3, "Третье", false)];
        order.Touch(2);
        order.Touch(3);
        order.Touch(2);

        CollectionAssert.AreEqual(new long[] { 2, 3, 1 }, order.Order(windows).Select(window => window.Handle).ToArray());
    }

    [TestMethod]
    [DataRow(0, 2L)]
    [DataRow(1, 3L)]
    [DataRow(2, 2L)]
    public void ClosingACardPreservesTheSelectionOrSelectsTheNextWindow(int closedIndex, long expected)
    {
        SwitchableWindow[] windows = [new(1, "Первое", false), new(2, "Второе", false), new(3, "Третье", false)];
        var session = new WindowSwitchSession(windows, foreground: 2, backwards: false, advanceFromForeground: false);

        Assert.IsTrue(session.Remove(windows[closedIndex]));

        Assert.DoesNotContain(windows[closedIndex], session.Items);
        Assert.AreEqual(expected, session.Selected?.Handle);
    }

    [TestMethod]
    public void ClosingTheLastWindowLeavesAnEmptySession()
    {
        var session = new WindowSwitchSession([new(1, "Окно", false)], foreground: 1, backwards: false);

        session.RemoveSelected();

        Assert.HasCount(0, session.Items);
        Assert.IsNull(session.Selected);
        Assert.IsFalse(session.Move(1));
    }
}
