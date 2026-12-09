using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockNativeMinimizeGateTests
{
    [TestMethod]
    public void OwnMinimizeAndDuplicateAreIgnoredButANewNativeClickIsNot()
    {
        var gate = new DockNativeMinimizeGate();
        gate.MarkDockRequest("A", 9, 1000);
        Assert.IsFalse(gate.TryAccept("A", 9, 1010, 1015));
        Assert.IsTrue(gate.TryAccept("B", 10, 1018, 1019));
        Assert.IsFalse(gate.TryAccept("A", 9, 1010, 1020));
        Assert.IsTrue(gate.TryAccept("A", 9, 1300, 1301));
    }

    [TestMethod]
    public void OldAndDifferentProcessEventsDoNotConsumeTheDockRequest()
    {
        var gate = new DockNativeMinimizeGate();
        gate.MarkDockRequest("A", 9, 2000);
        Assert.IsTrue(gate.TryAccept("A", 9, 1999, 2001));
        Assert.IsTrue(gate.TryAccept("A", 10, 2010, 2015));
        Assert.IsFalse(gate.TryAccept("A", 9, 2020, 2025));
    }

    [TestMethod]
    public void DeadlineAndSuppressionSurviveWindowsTickRollover()
    {
        var began = uint.MaxValue - 9;
        var gate = new DockNativeMinimizeGate();
        gate.MarkDockRequest("A", 9, began);
        Assert.AreEqual(DockGenieHandoff.MaximumNativeMinimizeStartAgeMs - 20,
            DockNativeMinimizeGate.MillisecondsRemaining(began, 10));
        Assert.IsFalse(gate.TryAccept("A", 9, 3, 10));
        Assert.AreEqual(0, DockNativeMinimizeGate.MillisecondsRemaining(began, 200));
    }
}
