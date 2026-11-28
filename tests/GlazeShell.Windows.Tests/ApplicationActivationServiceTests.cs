using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Tests.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ApplicationActivationServiceTests
{
    [TestMethod]
    public void RetryRestoresMinimizedWindow()
    {
        using var window = new Win32TestWindow("Activation restore test");
        Assert.IsTrue(User32.ShowWindowAsync(window.Handle, User32.SwMinimize));
        Assert.IsTrue(SpinWait.SpinUntil(() => User32.IsIconic(window.Handle), TimeSpan.FromSeconds(2)));

        _ = ApplicationActivationService.Activate(
            new SwitchableWindow((long)window.Handle, "Activation restore test", true),
            restoreMinimized: true, retry: true);

        Assert.IsTrue(SpinWait.SpinUntil(() => !User32.IsIconic(window.Handle), TimeSpan.FromSeconds(2)));
    }
}
