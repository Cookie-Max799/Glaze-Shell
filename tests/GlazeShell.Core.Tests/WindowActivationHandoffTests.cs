using GlazeShell.Core.Switching;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class WindowActivationHandoffTests
{
    [TestMethod]
    public void AllowsBrieflyUnsetOrOriginalForegroundAfterOverviewDismissal()
    {
        Assert.IsTrue(WindowActivationHandoff.CanClaimForeground(0, 1, 2));
        Assert.IsTrue(WindowActivationHandoff.CanClaimForeground(1, 1, 2));
        Assert.IsTrue(WindowActivationHandoff.CanClaimForeground(2, 1, 2));
    }

    [TestMethod]
    public void RecoversOnlyAnAutomaticBounceAndDoesNotOverrideNewInput()
    {
        Assert.IsTrue(WindowActivationHandoff.CanRecoverForeground(1, 1, 2, 45, 45));
        Assert.IsTrue(WindowActivationHandoff.CanRecoverForeground(0, 1, 2, 45, 45));
        Assert.IsFalse(WindowActivationHandoff.CanRecoverForeground(1, 1, 2, 45, 46));
        Assert.IsFalse(WindowActivationHandoff.CanRecoverForeground(1, 1, 2, null, null));
        Assert.IsFalse(WindowActivationHandoff.CanRecoverForeground(3, 1, 2, 45, 45));
    }

    [TestMethod]
    public void DoesNotTakeFocusBackFromAThirdWindow()
    {
        Assert.IsFalse(WindowActivationHandoff.CanClaimForeground(3, 1, 2));
        Assert.IsFalse(WindowActivationHandoff.CanClaimForeground(3, 1, 0));
    }
}
