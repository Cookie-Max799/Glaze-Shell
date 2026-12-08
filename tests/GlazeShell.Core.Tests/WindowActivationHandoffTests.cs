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
    public void PreviewWaitsThroughAnEarlyForegroundBounce()
    {
        var landing = new WindowLandingStability(wasMinimized: false);
        Assert.IsFalse(landing.CanReveal(true, TimeSpan.Zero));
        Assert.IsFalse(landing.CanReveal(false, TimeSpan.FromMilliseconds(45)));
        Assert.IsFalse(landing.CanReveal(true, TimeSpan.FromMilliseconds(80)));
        Assert.IsFalse(landing.CanReveal(true, TimeSpan.FromMilliseconds(199)));
        Assert.IsTrue(landing.CanReveal(true, TimeSpan.FromMilliseconds(200)));
    }

    [TestMethod]
    public void MinimizedWindowHasTimeToRestoreUnderPreview()
    {
        var landing = new WindowLandingStability(wasMinimized: true);
        Assert.IsFalse(landing.CanReveal(false, TimeSpan.Zero));
        Assert.IsFalse(landing.CanReveal(true, TimeSpan.FromMilliseconds(100)));
        Assert.IsFalse(landing.CanReveal(true, TimeSpan.FromMilliseconds(299)));
        Assert.IsTrue(landing.CanReveal(true, TimeSpan.FromMilliseconds(300)));
    }

    [TestMethod]
    public void UnresponsiveWindowDoesNotLeaveAStuckPreview()
    {
        var landing = new WindowLandingStability(wasMinimized: false);
        Assert.IsFalse(landing.CanReveal(false, TimeSpan.FromMilliseconds(519)));
        Assert.IsTrue(landing.CanReveal(false, TimeSpan.FromMilliseconds(520)));
    }

    [TestMethod]
    public void DoesNotTakeFocusBackFromAThirdWindow()
    {
        Assert.IsFalse(WindowActivationHandoff.CanClaimForeground(3, 1, 2));
        Assert.IsFalse(WindowActivationHandoff.CanClaimForeground(3, 1, 0));
    }
}
