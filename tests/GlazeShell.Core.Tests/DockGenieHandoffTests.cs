using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockGenieHandoffTests
{
    [TestMethod]
    public void NativeMinimizeBlendsFromTheFirstFrameAndDoesNotWaitThenReplay()
    {
        Assert.IsTrue(DockGenieHandoff.TryMinimizeFrame(0, true, out var first, out var firstOpacity));
        Assert.AreEqual(0, first);
        Assert.IsGreaterThan(0, firstOpacity);
        Assert.IsTrue(DockGenieHandoff.TryMinimizeFrame(32, true, out var next, out var nextOpacity));
        Assert.IsGreaterThan(first, next);
        Assert.IsGreaterThan(firstOpacity, nextOpacity);
        Assert.IsLessThan(1, nextOpacity);
        Assert.IsTrue(DockGenieHandoff.TryMinimizeFrame(64, true, out _, out var fullOpacity));
        Assert.AreEqual(1, fullOpacity);
        Assert.IsFalse(DockGenieHandoff.TryMinimizeFrame(WindowGenieMotion.DurationMs, true, out _, out _));
    }

    [TestMethod]
    public void FullEffectRemainsWhenNativeMotionIsOff()
    {
        Assert.IsTrue(DockGenieHandoff.TryMinimizeFrame(0, false, out var progress, out var opacity));
        Assert.AreEqual(0, progress);
        Assert.AreEqual(1, opacity);
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(30, 25, false));
        Assert.IsTrue(DockGenieHandoff.ShouldReleaseRestoreFrame(85, 65, false));
    }

    [TestMethod]
    public void TheOpaqueRestoreFrameIsRemovedOnceAfterNativeSettling()
    {
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(190, 130, true));
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(250, 10, true));
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(280, 100, true));
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(340, 24, true));
        Assert.IsTrue(DockGenieHandoff.ShouldReleaseRestoreFrame(340, 80, true));
        Assert.IsFalse(DockGenieHandoff.ShouldReleaseRestoreFrame(400, null, true));
        Assert.IsTrue(DockGenieHandoff.ShouldReleaseRestoreFrame(420, null, true));
    }

    [TestMethod]
    public void RestorePositionAllowsInvisibleResizeBordersButNotADifferentWindowSizeOrScreen()
    {
        Assert.IsTrue(DockGenieHandoff.IsSamePlacement(-1920, 0, 1920, 1080, -1912, 8, 1904, 1064));
        Assert.IsFalse(DockGenieHandoff.IsSamePlacement(-1920, 0, 1920, 1080, 0, 0, 1920, 1080));
        Assert.IsFalse(DockGenieHandoff.IsSamePlacement(0, 0, 1920, 1080, 0, 0, 1536, 864));
    }

    [TestMethod]
    public void LandingAcquiresFocusOnceAndNeverReclaimsItAfterUserIntervention()
    {
        Assert.IsTrue(DockGenieHandoff.ShouldRetryLandingFocus(40, true, true, true, false));
        Assert.IsTrue(DockGenieHandoff.ShouldRetryLandingFocus(90, true, true, true, false));
        Assert.IsFalse(DockGenieHandoff.ShouldRetryLandingFocus(90, true, true, false, false));
        Assert.IsFalse(DockGenieHandoff.ShouldRetryLandingFocus(90, true, false, true, false));
        Assert.IsFalse(DockGenieHandoff.ShouldRetryLandingFocus(90, true, true, true, true));
        Assert.IsFalse(DockGenieHandoff.ShouldRetryLandingFocus(90, false, true, true, false));
        Assert.IsFalse(DockGenieHandoff.ShouldRetryLandingFocus(250, true, true, true, false));
    }
}