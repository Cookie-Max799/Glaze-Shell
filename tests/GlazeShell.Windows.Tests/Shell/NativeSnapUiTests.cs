using GlazeShell.Windows.Shell;

namespace GlazeShell.Windows.Tests.Shell;

[TestClass]
public sealed class NativeSnapUiTests
{
    [TestMethod]
    public void RestoreKeepsDefaultsAndOnlyRestoresValuesStillOwnedByGlaze()
    {
        var settings = new Dictionary<string, object?>
        {
            ["EnableSnapAssistFlyout"] = 1,
            ["SnapAssist"] = 0,
        };
        var snapshot = NativeSnapUi.Capture(name => settings.GetValueOrDefault(name));
        Assert.IsNotNull(snapshot);

        settings["EnableSnapAssistFlyout"] = 0;
        settings["EnableSnapBar"] = 0;

        var changes = NativeSnapUi.GetRestoreChanges(snapshot, name => settings.GetValueOrDefault(name)).ToArray();
        CollectionAssert.AreEqual(new (string, int?)[] { ("EnableSnapAssistFlyout", 1), ("EnableSnapBar", null) }, changes);

        settings["EnableSnapAssistFlyout"] = 1;
        changes = NativeSnapUi.GetRestoreChanges(snapshot, name => settings.GetValueOrDefault(name)).ToArray();
        CollectionAssert.AreEqual(new (string, int?)[] { ("EnableSnapBar", null) }, changes);
    }

    [TestMethod]
    public void CaptureRejectsUnexpectedRegistryTypesBeforeWritingAnything()
    {
        var snapshot = NativeSnapUi.Capture(name => name == "EnableSnapBar" ? "1" : null);
        Assert.IsNull(snapshot);
    }
}
