using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockActivationGateTests
{
    [TestMethod]
    public void ReentrantClicksAreBlockedOnlyForTheSameApp()
    {
        var gate = new DockActivationGate();
        Assert.IsTrue(gate.TryBegin("app:editor", 0));
        Assert.IsFalse(gate.TryBegin("APP:EDITOR", 40));
        Assert.IsTrue(gate.TryBegin("app:calculator", 40));
        gate.Complete("app:editor", launched: false, 50);
        Assert.IsTrue(gate.TryBegin("app:editor", 55));
    }

    [TestMethod]
    public void NewlyVisibleWindowCanBeFocusedDuringLaunchGracePeriod()
    {
        var gate = new DockActivationGate();
        Assert.IsTrue(gate.TryBegin("app", 0));
        gate.Complete("app", launched: true, 10);
        Assert.IsTrue(gate.TryBegin("app", 20));
        Assert.IsFalse(gate.CanLaunch("app", 20));
        gate.Complete("app", launched: false, 25);
        Assert.IsFalse(gate.CanLaunch("app", 909));
        Assert.IsTrue(gate.CanLaunch("app", 910));
    }

    [TestMethod]
    public void FailedLaunchDoesNotDelayRetry()
    {
        var gate = new DockActivationGate();
        Assert.IsTrue(gate.TryBegin("app", 0));
        gate.Complete("app", launched: false, 10);
        Assert.IsTrue(gate.TryBegin("app", 20));
        Assert.IsTrue(gate.CanLaunch("app", 20));
    }
}
