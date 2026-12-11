using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class SwitcherExcludedWindowTests
{
    [TestMethod]
    public void WinUIStyleRefreshCannotExposeThePreviewInNativeSwitchers()
    {
        var preview = Create("Preview test");
        try
        {
            Assert.AreNotEqual(nint.Zero, preview);
            OverlayWindow.MakeTopMostToolWindow(preview);
            using var guard = SwitcherExcludedWindow.TryAttach(preview);
            Assert.IsNotNull(guard);

            var previous = User32.GetWindowLongPtr(preview, User32.GwlExStyle);
            _ = User32.SetWindowLongPtr(preview, User32.GwlExStyle,
                (nint)((previous | User32.WsExAppWindow) & ~User32.WsExToolWindow));
            OverlayWindow.SetNonActivating(preview, false);
            var style = User32.GetWindowLongPtr(preview, User32.GwlExStyle);
            Assert.AreEqual(0L, style & User32.WsExAppWindow);
            Assert.AreNotEqual(0L, style & User32.WsExToolWindow);
            Assert.AreEqual(0L, style & User32.WsExNoActivate);
        }
        finally { if (preview != 0) _ = User32.DestroyWindow(preview); }
    }

    [TestMethod]
    public void OwnedPreviewPopupsAreExcludedButOrdinaryWindowsAreKept()
    {
        var preview = Create("Preview test");
        var child = Create("Preview popup test", preview);
        var regular = Create("Ordinary window test");
        try
        {
            Assert.AreNotEqual(nint.Zero, preview);
            Assert.AreNotEqual(nint.Zero, child);
            Assert.AreNotEqual(nint.Zero, regular);
            OverlayWindow.MakeTopMostToolWindow(preview);
            using var guard = SwitcherExcludedWindow.TryAttach(preview);
            Assert.IsNotNull(guard);
            _ = User32.ShowWindow(regular, User32.SwShowNoActivate);
            _ = User32.ShowWindow(child, User32.SwShowNoActivate);

            Assert.IsTrue(SwitcherExcludedWindow.IsExcluded(child));
            Assert.IsFalse(SwitcherExcludedWindow.IsExcluded(regular));
            Assert.IsFalse(SwitchableApplicationProvider.TryGetGroupId(child, out _));
            Assert.IsTrue(SwitchableApplicationProvider.TryGetGroupId(regular, out _));
            var candidates = new SwitchableApplicationProvider().Snapshot(new RecentWindowOrder());
            Assert.IsFalse(candidates.Any(item => item.Handle == (long)child));
            Assert.IsTrue(candidates.Any(item => item.Handle == (long)regular));
        }
        finally
        {
            if (regular != 0) _ = User32.DestroyWindow(regular);
            if (child != 0) _ = User32.DestroyWindow(child);
            if (preview != 0) _ = User32.DestroyWindow(preview);
        }
    }

    [TestMethod]
    public void PreviewCanBeShownAfterTemporaryHideWithoutBecomingASwitcherEntry()
    {
        var preview = Create("Preview test");
        try
        {
            Assert.AreNotEqual(nint.Zero, preview);
            OverlayWindow.MakeTopMostToolWindow(preview);
            using var guard = SwitcherExcludedWindow.TryAttach(preview);
            Assert.IsNotNull(guard);

            for (var attempt = 0; attempt < 3; attempt++)
            {
                OverlayWindow.ShowWithoutActivation(preview);
                Assert.IsTrue(User32.IsWindowVisible(preview));
                Assert.IsTrue(SwitcherExcludedWindow.IsExcluded(preview));
                Assert.IsFalse(SwitchableApplicationProvider.TryGetGroupId(preview, out _));

                OverlayWindow.HideWithoutActivation(preview);
                Assert.IsFalse(User32.IsWindowVisible(preview));
            }
        }
        finally { if (preview != 0) _ = User32.DestroyWindow(preview); }
    }

    private static nint Create(string title, nint owner = default) =>
        User32.CreateWindowExW((uint)User32.WsExAppWindow, "STATIC", title,
            0x80000000u | (uint)User32.WsCaption, -25000, -25000, 200, 130, owner, 0, 0, 0);
}
