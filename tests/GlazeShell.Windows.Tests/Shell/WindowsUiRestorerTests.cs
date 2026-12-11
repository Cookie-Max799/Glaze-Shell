using System.Runtime.InteropServices;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.Shell;

[TestClass]
public sealed class WindowsUiRestorerTests
{
    [TestMethod]
    public void DesktopLayerKeepsToolWindowStyleWhenThePresenterChangesIt()
    {
        var window = User32.CreateWindowExW(0, "Static", "Test desktop layer", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, window);
        try
        {
            using var registration = new DesktopLayerRegistration(window, () => { });
            _ = User32.SetWindowLongPtr(window, User32.GwlExStyle, (nint)(User32.WsExAppWindow | User32.WsExClientEdge));
            _ = User32.SetWindowLongPtr(window, User32.GwlStyle, (nint)(User32.WsCaption | User32.WsThickFrame));
            OverlayWindow.EnsureDesktopLayerStyles(window);

            var style = User32.GetWindowLongPtr(window, User32.GwlExStyle);
            var frame = User32.GetWindowLongPtr(window, User32.GwlStyle);
            Assert.AreEqual(User32.WsExToolWindow | User32.WsExNoActivate,
                style & (User32.WsExToolWindow | User32.WsExNoActivate));
            Assert.AreEqual(0L, style & (User32.WsExAppWindow | User32.WsExClientEdge));
            Assert.AreEqual(0L, frame & (User32.WsCaption | User32.WsThickFrame));
            Assert.IsTrue(OverlayWindow.IsDesktopLayer(window));
            Assert.IsFalse(SwitchableApplicationProvider.TryGetGroupId(window, out _));
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [TestMethod]
    public void DesktopLayerDoesNotActivateOrDiscardMouseClicks()
    {
        var window = User32.CreateWindowExW(0, "Static", "Test desktop click", 0,
            0, 0, 100, 100, 0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, window);
        try
        {
            using var registration = new DesktopLayerRegistration(window, () => { });
            const uint wmMouseActivate = 0x0021;
            const int clientLeftClick = (0x0201 << 16) | 1;
            Assert.AreEqual((nint)3, SendMessage(window, wmMouseActivate, window, clientLeftClick));
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [TestMethod]
    public void DesktopLayerReceivesNativeInputCancellationWithoutChangingItsAppearance()
    {
        var window = User32.CreateWindowExW(0, "Static", "Test desktop cancel", 0,
            0, 0, 100, 100, 0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, window);
        try
        {
            var cancellations = 0;
            var appearanceChanges = 0;
            using (new DesktopLayerRegistration(window, () => appearanceChanges++, () => cancellations++))
            {
                _ = SendMessage(window, User32.WmCancelMode, 0, 0);
                Assert.AreEqual(1, cancellations);
                Assert.AreEqual(0, appearanceChanges);
            }
            _ = SendMessage(window, User32.WmCancelMode, 0, 0);
            Assert.AreEqual(1, cancellations);
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [TestMethod]
    public void BlankDesktopClickOnlyTargetsMinimizableApplicationWindows()
    {
        const uint overlappedWithMinimize = 0x00CA0000;
        var window = User32.CreateWindowExW(0, "Static", "Test normal window", overlappedWithMinimize,
            0, 0, 100, 100, 0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, window);
        try
        {
            _ = User32.ShowWindow(window, User32.SwShowNoActivate);
            _ = User32.GetWindowThreadProcessId(window, out var process);
            Assert.IsTrue(DesktopActions.CanMinimizeApplicationWindow(window, process));
            Assert.IsFalse(DesktopActions.TryMinimizeForegroundApplication(window, 0));
            using var registration = new DesktopLayerRegistration(window, () => { });
            Assert.IsFalse(DesktopActions.CanMinimizeApplicationWindow(window, process));
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [TestMethod]
    public void OverlayStaysOutOfSwitchersWhileItsSearchCanTakeFocus()
    {
        var window = User32.CreateWindowExW((uint)User32.WsExAppWindow, "Static", "Test top bar", 0,
            0, 0, 100, 100, 0, 0, 0, 0);
        Assert.AreNotEqual(nint.Zero, window);
        try
        {
            OverlayWindow.MakeTopMostToolWindow(window);
            var style = User32.GetWindowLongPtr(window, User32.GwlExStyle);
            Assert.AreEqual(User32.WsExToolWindow, style & (User32.WsExAppWindow | User32.WsExToolWindow));

            // A presenter can overwrite the native styles when it changes the window.
            _ = User32.SetWindowLongPtr(window, User32.GwlExStyle, (nint)(User32.WsExAppWindow | User32.WsExNoActivate));
            Assert.IsFalse(SwitchableApplicationProvider.TryGetGroupId(window, out _));

            OverlayWindow.SetNonActivating(window, false);
            style = User32.GetWindowLongPtr(window, User32.GwlExStyle);
            Assert.AreEqual(User32.WsExToolWindow,
                style & (User32.WsExAppWindow | User32.WsExToolWindow | User32.WsExNoActivate));
            Assert.IsFalse(SwitchableApplicationProvider.TryGetGroupId(window, out _));
        }
        finally
        {
            _ = User32.DestroyWindow(window);
        }
    }

    [TestMethod]
    public void WindowBehindTheMonitorEdgeIsOutside()
    {
        var monitor = new Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        var window = new Rect { Left = 0, Top = 1100, Right = 800, Bottom = 1200 };

        Assert.IsTrue(WindowsUiRestorer.IsOutsideMonitor(window, monitor));
    }

    [TestMethod]
    public void WindowOnTheMonitorIsNotOutside()
    {
        var monitor = new Rect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 };
        var window = new Rect { Left = 100, Top = 100, Right = 500, Bottom = 400 };

        Assert.IsFalse(WindowsUiRestorer.IsOutsideMonitor(window, monitor));
    }

    [TestMethod]
    public void WindowInsideAnotherMonitorIsNotOutside()
    {
        // Монитор определяется как ближайший к окну, поэтому окно на втором мониторе
        // остаётся на месте.
        var monitor = new Rect { Left = 1920, Top = 0, Right = 3840, Bottom = 1080 };
        var window = new Rect { Left = 2000, Top = 100, Right = 3000, Bottom = 400 };

        Assert.IsFalse(WindowsUiRestorer.IsOutsideMonitor(window, monitor));
    }

    [TestMethod]
    public void DesktopLayerIsInsertedAboveItsHost()
    {
        var host = User32.CreateWindowExW(0, "Static", "Test desktop host", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        var anchor = User32.CreateWindowExW(0, "Static", "Test desktop anchor", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        var layer = User32.CreateWindowExW(0, "Static", "Test desktop layer", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        try
        {
            Assert.AreNotEqual(nint.Zero, host);
            Assert.AreNotEqual(nint.Zero, layer);
            Assert.AreNotEqual(nint.Zero, anchor);
            Assert.IsTrue(User32.SetWindowPos(anchor, User32.HwndTop, 0, 0, 0, 0,
                User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate));
            Assert.IsTrue(User32.SetWindowPos(host, anchor, 0, 0, 0, 0,
                User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate));
            Assert.IsTrue(User32.SetWindowPos(layer, User32.HwndBottom, 0, 0, 0, 0,
                User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate));
            Assert.IsTrue(WindowsUiRestorer.PositionAboveDesktopHost(layer, host));
            Assert.AreEqual(layer, User32.GetWindow(host, User32.GwPreviousWindow));
            Assert.IsTrue(WindowsUiRestorer.PositionAboveDesktopHost(layer, host));
        }
        finally
        {
            if (layer != 0) _ = User32.DestroyWindow(layer);
            if (anchor != 0) _ = User32.DestroyWindow(anchor);
            if (host != 0) _ = User32.DestroyWindow(host);
        }
    }

    [TestMethod]
    public void PlacingDesktopLayerRemovesTopmostStyle()
    {
        var host = User32.CreateWindowExW(0, "Static", "Test desktop host", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        var layer = User32.CreateWindowExW(0, "Static", "Test desktop layer", 0, 0, 0, 100, 100,
            0, 0, 0, 0);
        try
        {
            Assert.AreNotEqual(nint.Zero, host);
            Assert.AreNotEqual(nint.Zero, layer);
            Assert.IsTrue(User32.SetWindowPos(layer, User32.HwndTopmost, 0, 0, 0, 0,
                User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate));

            Assert.IsTrue(WindowsUiRestorer.PositionAboveDesktopHost(layer, host));
            Assert.AreEqual(0L, User32.GetWindowLongPtr(layer, User32.GwlExStyle) & User32.WsExTopmost);
            Assert.AreEqual(layer, User32.GetWindow(host, User32.GwPreviousWindow));
        }
        finally
        {
            if (layer != 0) _ = User32.DestroyWindow(layer);
            if (host != 0) _ = User32.DestroyWindow(host);
        }
    }

    [TestMethod]
    public void HiddenExplorerHelpersDoNotInvalidateASafeDesktopLayer()
    {
        static nint Create() => User32.CreateWindowExW(0, "Static", "Desktop order test", 0x80000000,
            -24000, -24000, 120, 100, 0, 0, 0, 0);
        var host = Create();
        var helper = Create();
        var layer = Create();
        try
        {
            Assert.AreNotEqual(nint.Zero, host);
            Assert.AreNotEqual(nint.Zero, helper);
            Assert.AreNotEqual(nint.Zero, layer);
            var flags = User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate;
            Assert.IsTrue(User32.SetWindowPos(layer, User32.HwndTop, 0, 0, 0, 0, flags));
            Assert.IsTrue(User32.SetWindowPos(helper, layer, 0, 0, 0, 0, flags));
            Assert.IsTrue(User32.SetWindowPos(host, helper, 0, 0, 0, 0, flags));

            Assert.IsTrue(WindowsUiRestorer.HasSafeDesktopOrder(layer, host));
            Assert.IsTrue(WindowsUiRestorer.PositionAboveDesktopHost(layer, host));
            Assert.IsTrue(WindowsUiRestorer.HasSafeDesktopOrder(layer, host));

            OverlayWindow.ShowWithoutActivation(helper);
            Assert.IsTrue(OverlayWindow.IsPresentedWindow(helper));
            Assert.IsTrue(User32.SetWindowPos(helper, layer, 0, 0, 0, 0, flags));
            Assert.IsTrue(User32.SetWindowPos(host, helper, 0, 0, 0, 0, flags));
            Assert.IsFalse(WindowsUiRestorer.HasSafeDesktopOrder(layer, host));
        }
        finally
        {
            if (host != 0) _ = User32.DestroyWindow(host);
            if (helper != 0) _ = User32.DestroyWindow(helper);
            if (layer != 0) _ = User32.DestroyWindow(layer);
        }
    }

    [TestMethod]
    public void RestoreDoesNotThrowOnTheDesktop()
    {
        // Восстановление должно быть безопасным на живом рабочем столе: если панель задач
        // и значки на месте, ничего меняться не должно.
        var result = WindowsUiRestorer.Restore();

        Assert.IsNotNull(result);
        Assert.IsNotNull(result.Notes);
    }
}
