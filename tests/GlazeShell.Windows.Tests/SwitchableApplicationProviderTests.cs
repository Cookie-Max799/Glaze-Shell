using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Tests.WindowManagement;

namespace GlazeShell.Windows.Tests;

[TestClass]
[DoNotParallelize]
public sealed class SwitchableApplicationProviderTests
{
    [TestMethod]
    public void SnapshotIncludesUntitledWindowWithCaptionStyle()
    {
        using var window = new Win32TestWindow(string.Empty);
        var provider = new SwitchableApplicationProvider();

        var result = provider.Snapshot(new RecentWindowOrder());

        var match = result.Single(item => item.Handle == (long)window.Handle);
        Assert.IsFalse(string.IsNullOrWhiteSpace(match.Title));
    }
}
