using GlazeShell.Windows.Interop;
using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class ShellContextMenuTests
{
    [TestMethod]
    public void WindowsProvidesCommandsForAFileAndItsFolderBackground()
    {
        var directory = Directory.CreateTempSubdirectory("glaze-shell-menu-");
        var path = Path.Combine(directory.FullName, "document.txt");
        try
        {
            var template = new ShellNewFile(".txt", "Document", null, [0x41]);
            template.Create(path);
            Assert.ThrowsExactly<IOException>(() => template.Create(path));
            Assert.AreEqual("A", File.ReadAllText(path));

            Assert.IsTrue(ComApartment.Run(() => ShellContextMenu.WithMenu(path, false, (_, _, count) => count > 0)));
            Assert.IsTrue(ComApartment.Run(() =>
                ShellContextMenu.WithMenu(directory.FullName, true, (_, _, count) => count > 0)));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }
}
