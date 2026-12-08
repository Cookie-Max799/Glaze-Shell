using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class ShellRecycleBinTests
{
    [TestMethod]
    [DataRow(@"C:\Users\User\Desktop\file.txt", true)]
    [DataRow(@"D:\Desktop\folder", true)]
    [DataRow(@"C:\", false)]
    [DataRow(@"C:\folder\..", false)]
    [DataRow(@"C:folder\file.txt", false)]
    [DataRow(@"\\server\share\file.txt", false)]
    [DataRow(@"\\?\C:\Users\User\Desktop\file.txt", false)]
    [DataRow(@"C:\desktop\file.txt:alternate", false)]
    [DataRow(@"C:\desktop\*.txt", false)]
    public void RecyclePreflightRequiresAFileSystemItemOnALocalDrive(string path, bool expected) =>
        Assert.AreEqual(expected, ShellRecycleBin.IsLocalFilePath(path));

    [TestMethod]
    public void InvalidBatchIsRejectedBeforeAnyFileOperation()
    {
        Assert.IsTrue(ShellRecycleBin.TryMove(0, []));
        Assert.ThrowsExactly<IOException>(() => ShellRecycleBin.TryMove(0, [@"\\server\share\file.txt"]));
    }
}
