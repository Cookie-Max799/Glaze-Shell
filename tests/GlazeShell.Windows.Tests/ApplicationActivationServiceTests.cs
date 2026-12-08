using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Tests.WindowManagement;
using GlazeShell.Windows.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ApplicationActivationServiceTests
{
    [TestMethod]
    public void KeepAboveRestoresPanelOrderAfterOverviewMovesToTop()
    {
        using var panel = new Win32TestWindow("Panel order test");
        using var overview = new Win32TestWindow("Overview order test");
        OverlayWindow.RaiseTopMost(panel.Handle);
        OverlayWindow.RaiseTopMost(overview.Handle);
        Assert.IsTrue(IsAbove(overview.Handle, panel.Handle));

        OverlayWindow.KeepAbove(panel.Handle, overview.Handle);

        Assert.IsTrue(IsAbove(panel.Handle, overview.Handle));
    }

    [TestMethod]
    public void RetryRaisesAnOverlappedSmallWindowWithoutResizingIt()
    {
        using var small = new Win32TestWindow("Small window activation test");
        using var large = new Win32TestWindow("Overlapping window activation test");
        var flags = User32.SwpNoActivate | User32.SwpShowWindow;
        Assert.IsTrue(User32.SetWindowPos(small.Handle, User32.HwndTop, 140, 140, 320, 240, flags));
        Assert.IsTrue(User32.SetWindowPos(large.Handle, User32.HwndTop, 80, 80, 680, 500, flags));
        Assert.IsTrue(IsAbove(large.Handle, small.Handle));
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(small.Handle, out var before));
        if (!OverlayWindow.ActivateForInput(large.Handle, attachTarget: true, raise: true))
        {
            Assert.Inconclusive("Windows denied foreground access to the test window.");
        }

        _ = ApplicationActivationService.Activate(
            new SwitchableWindow((long)small.Handle, "Small window activation test", false),
            restoreMinimized: true, retry: true);

        Assert.IsTrue(SpinWait.SpinUntil(() => IsAbove(small.Handle, large.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(small.Handle, out var after));
        Assert.AreEqual(before, after);
    }

    [TestMethod]
    public void ActivatedTargetKeepsForegroundWhenOverviewHides()
    {
        using var target = new Win32TestWindow("Window switch target");
        using var overview = new Win32TestWindow("Window switch overview");
        if (!OverlayWindow.ActivateForInput(overview.Handle, attachTarget: true))
            Assert.Inconclusive("Windows denied foreground access to the test overview.");

        var selected = new SwitchableWindow((long)target.Handle, "Window switch target", false);
        _ = ApplicationActivationService.Activate(selected, restoreMinimized: true, retry: true);
        Assert.IsTrue(SpinWait.SpinUntil(() => ApplicationActivationService.IsForeground(selected),
            TimeSpan.FromSeconds(2)), "The selected window never took foreground.");
        OverlayWindow.HideWithoutActivation(overview.Handle);
        Assert.IsTrue(ApplicationActivationService.IsForeground(selected), "Closing the overview changed foreground.");
    }

    [TestMethod]
    public void RetryRestoresMinimizedWindow()
    {
        using var window = new Win32TestWindow("Activation restore test");
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(window.Handle, out var initialBounds));
        Assert.IsTrue(DesktopThumbnail.CanUseLiveSource(window.Handle));
        Assert.IsTrue(User32.ShowWindowAsync(window.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => User32.IsIconic(window.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsFalse(DesktopThumbnail.CanUseLiveSource(window.Handle));
        Assert.IsTrue(OverlayWindow.TryGetRestoreBounds(window.Handle, out var restoreBounds));
        Assert.AreEqual(initialBounds, restoreBounds);

        _ = ApplicationActivationService.Activate(
            new SwitchableWindow((long)window.Handle, "Activation restore test", true),
            restoreMinimized: true, retry: true);

        Assert.IsTrue(SpinWait.SpinUntil(() => !User32.IsIconic(window.Handle), TimeSpan.FromSeconds(2)));
        Assert.IsTrue(DesktopThumbnail.CanUseLiveSource(window.Handle));
    }

    [TestMethod]
    public void HiddenWindowIsNotALiveThumbnailSource()
    {
        using var window = new Win32TestWindow("Thumbnail source test");
        Assert.IsTrue(DesktopThumbnail.CanUseLiveSource(window.Handle));

        OverlayWindow.HideWithoutActivation(window.Handle);
        Assert.IsFalse(DesktopThumbnail.CanUseLiveSource(window.Handle));

        OverlayWindow.ShowWithoutActivation(window.Handle);
        Assert.IsTrue(DesktopThumbnail.CanUseLiveSource(window.Handle));
    }

    [TestMethod]
    public void HostedApplicationUsesNativeWindowOwnerForActivationIdentity()
    {
        var candidate = new SwitchableApplicationProvider.Candidate(
            (nint)234, OwnerProcessId: 456, ApplicationProcessId: 789,
            Title: string.Empty, IsMinimized: true, GroupId: "uwp:789");

        var window = candidate.ToWindow("Hosted app", "HostedApp.exe", 1.6);

        Assert.AreEqual(234L, window.Handle);
        Assert.AreEqual(456, window.ProcessId);
        Assert.AreEqual("Hosted app", window.Title);
        Assert.AreEqual("HostedApp.exe", window.ExecutablePath);
        Assert.IsTrue(window.IsMinimized);
    }

    private static bool IsAbove(nint expected, nint window)
    {
        for (var depth = 0; depth < 256 && window != 0; depth++)
        {
            window = User32.GetWindow(window, User32.GwPreviousWindow);
            if (window == expected)
            {
                return true;
            }
        }

        return false;
    }
}
