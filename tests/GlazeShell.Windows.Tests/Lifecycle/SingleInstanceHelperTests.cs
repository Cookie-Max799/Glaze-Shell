using System.Globalization;
using GlazeShell.Windows.Lifecycle;
using GlazeShell.Windows.Tests.WindowManagement;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Tests.Lifecycle;

[TestClass]
[DoNotParallelize] // Работает с реальными окнами и named mutex: выполняется вне параллельной группы.
public sealed class SingleInstanceHelperTests
{
    private static string UniqueMutexName() =>
        "GlazeShell.Test.SingleInstance." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

    [TestMethod]
    public void AcquireReturnsLeaseForFirstInstance()
    {
        using var lease = SingleInstanceHelper.Acquire(UniqueMutexName());
        Assert.IsNotNull(lease);
    }

    [TestMethod]
    public void AcquireReturnsNullForSameNameFromAnotherThread()
    {
        var name = UniqueMutexName();
        using var first = SingleInstanceHelper.Acquire(name);
        Assert.IsNotNull(first);

        SingleInstanceLease? second = null;
        var thread = new Thread(() => second = SingleInstanceHelper.Acquire(name));
        thread.Start();
        thread.Join();

        // Named mutex реентерабелен внутри одного потока, поэтому второй экземпляр
        // проверяется с другого потока: именно так его увидит второй процесс.
        Assert.IsNull(second);
    }

    [TestMethod]
    public void AcquireSucceedsAgainAfterLeaseIsDisposed()
    {
        var name = UniqueMutexName();
        var first = SingleInstanceHelper.Acquire(name);
        Assert.IsNotNull(first);
        first!.Dispose();

        using var second = SingleInstanceHelper.Acquire(name);
        Assert.IsNotNull(second);
    }

    [TestMethod]
    public void LeaseDisposeIsIdempotent()
    {
        var lease = SingleInstanceHelper.Acquire(UniqueMutexName());
        Assert.IsNotNull(lease);

        lease!.Dispose();
        lease.Dispose();
    }

    [TestMethod]
    public void DistinctNamesDoNotConflict()
    {
        using var first = SingleInstanceHelper.Acquire(UniqueMutexName());
        using var second = SingleInstanceHelper.Acquire(UniqueMutexName());

        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
    }

    [TestMethod]
    public void FindMainWindowIgnoresUnmarkedWindows()
    {
        using var window = new Win32TestWindow("Unmarked GlazeShell window");
        Assert.AreEqual(0, SingleInstanceHelper.FindMainWindow());
    }

    [TestMethod]
    public void FindMainWindowFindsMarkedWindow()
    {
        using var window = new Win32TestWindow("GlazeShell single instance window");
        SingleInstanceHelper.MarkMainWindow(window.Handle);
        try
        {
            using var auxiliaryWindow = new Win32TestWindow("GlazeShell auxiliary window");
            Assert.AreEqual(window.Handle, SingleInstanceHelper.FindMainWindow());
        }
        finally
        {
            SingleInstanceHelper.UnmarkMainWindow(window.Handle);
        }
    }

    [TestMethod]
    public void ActivateExistingInstanceRestoresMinimizedWindowWithoutTray()
    {
        using var window = new Win32TestWindow("GlazeShell single instance activation");
        SingleInstanceHelper.MarkMainWindow(window.Handle);
        try
        {
            Assert.IsTrue(User32.ShowWindowAsync(window.Handle, User32.SwMinimize));
            Assert.IsTrue(SpinWait.SpinUntil(() => User32.IsIconic(window.Handle), TimeSpan.FromSeconds(2)));
            SingleInstanceHelper.ActivateExistingInstance();
            Assert.IsTrue(SpinWait.SpinUntil(() =>
                !User32.IsIconic(window.Handle) && User32.IsWindowVisible(window.Handle), TimeSpan.FromSeconds(2)));
        }
        finally
        {
            SingleInstanceHelper.UnmarkMainWindow(window.Handle);
        }
    }
}