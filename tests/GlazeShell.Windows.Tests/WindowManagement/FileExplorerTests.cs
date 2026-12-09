using GlazeShell.Core.Models;
using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class FileExplorerTests
{
    [TestMethod]
    [DataRow("CabinetWClass", true)]
    [DataRow("ExploreWClass", true)]
    [DataRow("Progman", false)]
    [DataRow("WorkerW", false)]
    [DataRow("Shell_TrayWnd", false)]
    [DataRow("Shell_SecondaryTrayWnd", false)]
    public void OnlyFolderWindowsAreTargets(string windowClass, bool expected) =>
        Assert.AreEqual(expected, FileExplorer.IsFolderWindowClass(windowClass));

    [TestMethod]
    public void RecognizesTrustedExplorerIdentityButNotArbitraryExecutable()
    {
        Assert.IsTrue(FileExplorer.IsApplication(FileExplorer.ExecutablePath));
        Assert.IsTrue(FileExplorer.IsApplication(null, "Microsoft.Windows.Explorer"));
        Assert.IsFalse(FileExplorer.IsApplication(@"C:\Other\explorer.exe"));

        var other = new WindowInfo("A", "test", 15, "explorer", @"C:\Other\explorer.exe");
        Assert.IsFalse(FileExplorer.HostsWindow(other));
    }

    [TestMethod]
    public void LaunchRequestsAnActualShellFolder()
    {
        var request = FileExplorer.CreateOpenRequest();

        Assert.IsTrue(request.UseShellExecute);
        Assert.AreEqual("shell:MyComputerFolder", request.FileName);
    }
    [TestMethod]
    [DataRow("shell:Downloads", true)]
    [DataRow("file:///D:/Redirected%20Folders/Downloads/", true)]
    [DataRow("file:///d:/redirected%20folders/downloads", true)]
    [DataRow("file:///D:/Redirected%20Folders/Downloads/Archive", false)]
    [DataRow("file:///C:/Users/Test/Downloads", false)]
    [DataRow("https://example.test/Downloads", false)]
    public void DownloadsUsesTheActualKnownFolderLocation(string location, bool expected) =>
        Assert.AreEqual(expected, FileExplorer.IsDownloadsLocation(location, @"D:\Redirected Folders\Downloads"));
}
