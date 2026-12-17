using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockFolderLocationTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void NestedFoldersReturnOneLevelAtATime(bool canReturnToGroup)
    {
        var root = DockFolderLocation.OpenRoot(@"C:\Root", canReturnToGroup);
        var child = root.OpenChild(@"C:\Root\Child");
        var nested = child.OpenChild(@"C:\Root\Child\Nested");

        Assert.AreEqual(@"C:\Root\Child\Nested", nested.Path);
        Assert.IsTrue(nested.CanGoBack);
        Assert.AreSame(child, nested.Parent);
        Assert.IsTrue(child.CanGoBack);
        Assert.AreSame(root, child.Parent);
        Assert.IsFalse(child.ReturnsToGroup);
        Assert.IsNull(root.Parent);
        Assert.AreEqual(canReturnToGroup, root.CanGoBack);
        Assert.AreEqual(canReturnToGroup, root.ReturnsToGroup);
    }
}
