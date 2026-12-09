using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class DockPreviewMediaTests
{
    [TestMethod]
    [DataRow(true, false, true)]
    [DataRow(true, true, false)]
    [DataRow(false, true, false)]
    [DataRow(false, false, false)]
    public void OnlyVisibleEligibleWindowsUseDwm(bool eligible, bool minimized, bool expected)
    {
        Assert.AreEqual(expected, DockPreviewMedia.UseLiveThumbnail(eligible, minimized));
    }
}
