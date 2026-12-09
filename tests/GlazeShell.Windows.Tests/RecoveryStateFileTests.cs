using GlazeShell.Windows.Lifecycle;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class RecoveryStateFileTests
{
    private string _root = string.Empty;

    [TestInitialize]
    public void Initialize() => _root = TestShortcutFactory.CreateTemporaryRoot();

    [TestCleanup]
    public void Cleanup() => TestShortcutFactory.DeleteRoot(_root);

    [TestMethod]
    public void RecoverySnapshotRoundTripsAndCannotBeOverwritten()
    {
        var path = Path.Combine(_root, "recovery.json");
        Assert.IsNull(RecoveryStateFile.Read<Snapshot>(path));
        var original = new Snapshot("Initial", 1);
        RecoveryStateFile.SaveNew(path, original);
        Assert.ThrowsExactly<IOException>(() => RecoveryStateFile.SaveNew(path, new Snapshot("Later", 2)));
        Assert.AreEqual(original, RecoveryStateFile.Read<Snapshot>(path));
        Assert.HasCount(1, Directory.GetFiles(_root));
        RecoveryStateFile.Delete(path);
        Assert.IsNull(RecoveryStateFile.Read<Snapshot>(path));
    }

    [TestMethod]
    public void RecoverySnapshotAcceptsExistingUtf8FilesWithBom()
    {
        var path = Path.Combine(_root, "recovery.json");
        File.WriteAllText(path, """{"Name":"Before","Mode":1}""", System.Text.Encoding.UTF8);
        Assert.AreEqual(new Snapshot("Before", 1), RecoveryStateFile.Read<Snapshot>(path));
    }

    [TestMethod]
    public void RecoverySnapshotHasAByteLimitForReadingAndWriting()
    {
        var path = Path.Combine(_root, "recovery.json");
        var tooLarge = new Snapshot(new string('x', RecoveryStateFile.MaximumBytes), 1);
        Assert.ThrowsExactly<InvalidDataException>(() => RecoveryStateFile.SaveNew(path, tooLarge));
        Assert.IsFalse(File.Exists(path));
        using (var stream = File.Create(path)) stream.SetLength(RecoveryStateFile.MaximumBytes + 1);
        Assert.ThrowsExactly<InvalidDataException>(() => RecoveryStateFile.Read<Snapshot>(path));
    }

    public sealed record Snapshot(string Name, int Mode);
}
