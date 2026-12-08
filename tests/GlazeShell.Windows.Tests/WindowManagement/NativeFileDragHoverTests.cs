using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class NativeFileDragHoverTests
{
    [TestMethod]
    public async Task NativeOleTargetRegistersAndRevokesForAnArtworkWindow()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var window = User32.CreateWindowExW(0, "Static", "Glaze native drag test",
                0, 0, 0, 10, 10, 0, 0, 0, 0);
            try
            {
                Assert.AreNotEqual(nint.Zero, window);
                using (var hover = new NativeFileDragHover(window, _ => { }))
                    Assert.IsTrue(hover.IsRegistered);
                using (var next = new NativeFileDragHover(window, _ => { }))
                    Assert.IsTrue(next.IsRegistered);
                completed.SetResult();
            }
            catch (Exception exception) { completed.SetException(exception); }
            finally
            {
                if (window != 0) _ = User32.DestroyWindow(window);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
