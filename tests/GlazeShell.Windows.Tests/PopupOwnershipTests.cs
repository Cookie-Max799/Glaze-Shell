using GlazeShell.Windows.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class PopupOwnershipTests
{
    [TestMethod]
    public void PanelAndOwnedMenusAreNotTreatedAsUnrelatedWindows()
    {
        const uint popup = 0x8000_0000u;
        nint panel = 0, menu = 0, submenu = 0, other = 0;
        try
        {
            panel = User32.CreateWindowExW(0, "STATIC", "", popup, 0, 0, 40, 40, 0, 0, 0, 0);
            menu = User32.CreateWindowExW(0, "STATIC", "", popup, 0, 0, 40, 40, panel, 0, 0, 0);
            submenu = User32.CreateWindowExW(0, "STATIC", "", popup, 0, 0, 40, 40, menu, 0, 0, 0);
            other = User32.CreateWindowExW(0, "STATIC", "", popup, 0, 0, 40, 40, 0, 0, 0, 0);
            Assert.AreNotEqual(nint.Zero, panel);
            Assert.AreNotEqual(nint.Zero, menu);
            Assert.AreNotEqual(nint.Zero, submenu);
            Assert.AreNotEqual(nint.Zero, other);
            Assert.IsTrue(OverlayWindow.IsWindowOrOwnedBy(panel, panel));
            Assert.IsTrue(OverlayWindow.IsWindowOrOwnedBy(menu, panel));
            Assert.IsTrue(OverlayWindow.IsWindowOrOwnedBy(submenu, panel));
            Assert.IsFalse(OverlayWindow.IsWindowOrOwnedBy(other, panel));
            Assert.IsFalse(OverlayWindow.IsWindowOrOwnedBy(0, panel));
            Assert.IsFalse(OverlayWindow.IsWindowOrOwnedBy(panel, 0));
        }
        finally
        {
            foreach (var hwnd in new[] { submenu, menu, panel, other })
                if (hwnd != 0) _ = User32.DestroyWindow(hwnd);
        }
    }
}
