using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class PointerClickReleaseTests
{
    [TestMethod]
    public void DismissesOnlyOnReleaseOfACompleteClick()
    {
        var click = new PointerClickRelease();
        Assert.IsFalse(click.Observe(true, true, 10, 10, 5, 0));
        Assert.IsFalse(click.Observe(true, true, 11, 12, 5, 60));
        Assert.IsTrue(click.Observe(false, true, 11, 12, 5, 80));
        Assert.IsFalse(click.Observe(false, true, 11, 12, 5, 100));
    }

    [TestMethod]
    public void DragReturningToPressPointDoesNotDismiss()
    {
        var click = new PointerClickRelease();
        Assert.IsFalse(click.Observe(true, true, 10, 10, 5, 0));
        Assert.IsFalse(click.Observe(true, true, 25, 16, 5, 80));
        Assert.IsFalse(click.Observe(false, true, 10, 10, 5, 160));
    }

    [TestMethod]
    public void DropsAndInterruptedPressesAreNotClicks()
    {
        var click = new PointerClickRelease();
        Assert.IsFalse(click.Observe(true, false, 10, 10, 5, 0));
        Assert.IsFalse(click.Observe(true, true, 10, 10, 5, 80));
        Assert.IsFalse(click.Observe(false, true, 10, 10, 5, 160));
        Assert.IsFalse(click.Observe(true, true, 10, 10, 5, 200));
        Assert.IsFalse(click.Observe(false, true, 10, 10, 5, 1300));
        Assert.IsFalse(click.Observe(true, true, 10, 10, 5, 2000));
        Assert.IsFalse(click.Observe(false, true, 110, 110, 5, 2050));
    }
}
