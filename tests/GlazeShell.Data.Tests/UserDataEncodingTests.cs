using System.Text;
using GlazeShell.Data.Persistence;

namespace GlazeShell.Data.Tests;

[TestClass]
public sealed class UserDataEncodingTests
{
    [TestMethod]
    public void AtomicWritePreservesExactUtf8AcrossBufferBoundary()
    {
        using var temp = new TempUserData(createThemesDirectory: false);
        const string filename = "encoding.json";
        var path = temp.GetPath(filename);
        var directory = new UserDataDirectory(Path.GetDirectoryName(path)!);
        var content = new string('a', 4095) + "🙂Кириллица";
        var expected = Encoding.UTF8.GetBytes(content);

        directory.WriteDocument(filename, content, expected.Length);

        CollectionAssert.AreEqual(expected, File.ReadAllBytes(path));
        Assert.AreEqual(content, directory.ReadDocument(filename, expected.Length).Content);
    }
}
