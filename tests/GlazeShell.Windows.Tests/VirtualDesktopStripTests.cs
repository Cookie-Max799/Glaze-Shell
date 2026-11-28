using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.Tests.WindowManagement;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class VirtualDesktopStripTests
{
    [TestMethod]
    public void ReadIdentifiesDesktopsOnSupportedExplorer()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) ||
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 27000) ||
            User32.FindWindow("Shell_TrayWnd", null) == 0)
        {
            Assert.Inconclusive("Requires Explorer on Windows 11 24H2 or 25H2.");
        }

        var desktops = VirtualDesktopStrip.Read();

        Assert.IsNotEmpty(desktops);
        Assert.IsTrue(desktops.All(desktop => desktop.CanEdit && desktop.Id is { } id && id != Guid.Empty));
        Assert.AreEqual(1, desktops.Count(desktop => desktop.IsCurrent));
    }

    [TestMethod]
    public void OpenWindowIsListedUnderItsDesktop()
    {
        var current = VirtualDesktopStrip.Read().SingleOrDefault(desktop => desktop.IsCurrent);
        if (current?.Id is not { } id)
        {
            Assert.Inconclusive("Requires a current Explorer desktop.");
            return;
        }

        const string title = "Glaze Shell desktop window association test";
        using var window = new Win32TestWindow(title);
        var listed = SpinWait.SpinUntil(
            () => VirtualDesktopStrip.ReadWindows().TryGetValue(id, out var titles) && titles.Any(entry => entry.Title == title),
            TimeSpan.FromSeconds(2));

        Assert.IsTrue(listed);
    }
}
