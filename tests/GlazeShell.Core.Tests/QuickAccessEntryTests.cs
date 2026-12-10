using GlazeShell.Core.Models;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class QuickAccessEntryTests
{
    [TestMethod]
    [DataRow("https://mail.google.com/", true)]
    [DataRow("http://example.test/", true)]
    [DataRow("file:///C:/test.txt", false)]
    [DataRow("ms-settings:sound", false)]
    [DataRow("javascript:alert(1)", false)]
    [DataRow("https://name:secret@example.test/", false)]
    [DataRow("https://example.test/\n", false)]
    public void WebsitesAcceptOnlyNormalHttpAddresses(string address, bool allowed) =>
        Assert.AreEqual(allowed, QuickAccessEntry.ParseWebsite(address) is not null);

    [TestMethod]
    [DataRow(@"C:\Windows\explorer.exe", WindowType.Application, 2, null, false)]
    [DataRow(@"C:\WindowsApps\Contoso\App.exe", WindowType.Application, 2, null, true)]
    [DataRow(@"C:\Program Files\Browser\Browser.exe", WindowType.Application, 1, null, false)]
    [DataRow(@"C:\Program Files\Browser\Browser.exe", WindowType.Dialog, 2, null, false)]
    [DataRow(@"C:\Program Files\Browser\Browser.exe", WindowType.Application, 2, "parent", false)]
    public void RunningWindowFilterKeepsUserWindowsOnly(string path, WindowType type, int pid, string? owner, bool expected)
    {
        var window = new WindowInfo("id", "Visible window", pid, executablePath: path, type: type, ownerId: owner);
        Assert.AreEqual(expected, QuickAccessEntry.IncludeRunningWindow(window, 1, @"C:\Windows"));
    }
}
