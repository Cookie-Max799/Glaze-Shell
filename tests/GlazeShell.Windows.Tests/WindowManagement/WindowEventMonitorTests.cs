using System.Collections.Concurrent;
using GlazeShell.Core.Services;
using GlazeShell.Core.Events;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class WindowEventMonitorTests
{
    private readonly ConcurrentQueue<Exception> _errors = new();

    [TestCleanup]
    public void Cleanup()
    {
        if (_errors.TryDequeue(out var failure))
        {
            Assert.Fail($"An event dispatch failed: {failure.Message}");
        }
    }

    [TestMethod]
    public void RestartsCleanlyAfterEachStop()
    {
        // Хуки снимает поток, который их установил: после каждой остановки следующий
        // монитор снова устанавливает хуки и сообщает готовность.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            using var monitor = new WindowEventMonitor(CreateEvents(), skipOwnProcess: false);

            if (!monitor.Start())
            {
                Assert.Inconclusive("WinEvent hooks are unavailable in this environment.");
                return;
            }
        }
    }

    [TestMethod]
    public void NativeMinimizePublishesTimestampAndExactWindowWithoutConsumingTheEvent()
    {
        const string title = "Native minimize event fixture";
        var events = CreateEvents();
        using var monitor = new WindowEventMonitor(events, skipOwnProcess: false);
        if (!monitor.Start())
        {
            Assert.Inconclusive("WinEvent hooks are unavailable.");
            return;
        }

        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscribedOpen = events.Subscribe<WindowOpened>(value =>
        {
            if (value.Window.Title == title) shown.TrySetResult();
        });
        using var fixture = new Win32TestWindow(title);
        Assert.IsTrue(shown.Task.Wait(TimeSpan.FromSeconds(4)), "No native window-open signal was delivered.");
        var started = new TaskCompletionSource<WindowMinimizeStarted>(TaskCreationOptions.RunContinuationsAsynchronously);
        var state = new TaskCompletionSource<WindowStateChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscribed = events.Subscribe<WindowMinimizeStarted>(value =>
        {
            if (value.Window.Id == fixture.Id) started.TrySetResult(value);
        });
        using var subscribedState = events.Subscribe<WindowStateChanged>(value =>
        {
            if (value.Window.Id == fixture.Id && value.Window.State == WindowState.Minimized) state.TrySetResult(value);
        });

        Assert.IsTrue(User32.ShowWindowAsync(fixture.Handle, User32.SwMinimize));
        Assert.IsTrue(started.Task.Wait(TimeSpan.FromSeconds(4)), "No native minimize-start signal was delivered.");
        Assert.IsTrue(state.Task.Wait(TimeSpan.FromSeconds(4)), "The existing window-state event must still be delivered.");
        Assert.AreEqual(Environment.ProcessId, started.Task.Result.Window.ProcessId);
        Assert.IsTrue(started.Task.Result.LastVisibleBounds is { Width: > 0, Height: > 0 });
        Assert.IsLessThan(4000u, unchecked((uint)Environment.TickCount - started.Task.Result.EventTime));
        Assert.IsTrue(User32.IsIconic(fixture.Handle));
        Assert.IsFalse(OverlayWindow.IsHiddenWithoutMinimizing(fixture.Handle));
    }

    [TestMethod]
    public async Task HideDoesNotPublishDestructionButClosingDoes()
    {
        using var fixture = new Win32TestWindow("Window close effect fixture");
        var thread = User32.GetWindowThreadProcessId(fixture.Handle, out _);
        var events = CreateEvents();
        using var monitor = new WindowEventMonitor(events, skipOwnProcess: false);
        if (!monitor.Start())
        {
            Assert.Inconclusive("WinEvent hooks are unavailable.");
            return;
        }

        var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destroyed = new TaskCompletionSource<WindowDestroyed>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var appearance = events.Subscribe<WindowClosed>(value =>
        {
            if (value.Window.Id == fixture.Id) hidden.TrySetResult();
        });
        using var lifetime = events.Subscribe<WindowDestroyed>(value =>
        {
            if (value.Handle == fixture.Handle) destroyed.TrySetResult(value);
        });

        Assert.IsTrue(User32.ShowWindowAsync(fixture.Handle, User32.SwHide));
        await hidden.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.IsFalse(destroyed.Task.IsCompleted);
        Assert.IsTrue(OverlayWindow.IsHiddenWithoutMinimizing(fixture.Handle));

        Assert.IsTrue(User32.PostMessage(fixture.Handle, User32.WmClose, 0, 0));
        var closed = await destroyed.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.AreEqual(thread, closed.ThreadId);
    }

    [TestMethod]
    public async Task ClosingJustShownWindowReportsItsLastVisibleBounds()
    {
        const string title = "Quick close geometry fixture";
        var events = CreateEvents();
        using var monitor = new WindowEventMonitor(events, skipOwnProcess: false);
        if (!monitor.Start())
        {
            Assert.Inconclusive("WinEvent hooks are unavailable.");
            return;
        }

        var appeared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destroyed = new TaskCompletionSource<WindowDestroyed>(TaskCreationOptions.RunContinuationsAsynchronously);
        nint handle = 0;
        using var appearance = events.Subscribe<WindowOpened>(value =>
        {
            if (value.Window.Title == title &&
                NativeWindowEnumerator.TryParseId(value.Window.Id, out var hwnd) && User32.IsWindowVisible(hwnd))
                appeared.TrySetResult();
        });
        using var lifetime = events.Subscribe<WindowDestroyed>(value =>
        {
            if (value.Handle == handle) destroyed.TrySetResult(value);
        });

        using var fixture = new Win32TestWindow(title);
        handle = fixture.Handle;
        await appeared.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.IsTrue(OverlayWindow.TryGetWindowBounds(handle, out var expected));
        Assert.IsTrue(User32.PostMessage(handle, User32.WmClose, 0, 0));
        var closed = await destroyed.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.IsNotNull(closed.LastVisibleBounds);
        var bounds = closed.LastVisibleBounds.Value;
        Assert.IsTrue(bounds.Contains(expected.X + expected.Width / 2, expected.Y + expected.Height / 2));
    }

    [TestMethod]
    public async Task ClosingAWindowAlreadyOpenAtStartupRetainsItsVisibleFrame()
    {
        using var fixture = new Win32TestWindow("Window visible before monitor startup");
        var events = CreateEvents();
        using var monitor = new WindowEventMonitor(events, skipOwnProcess: false);
        var destroyed = new TaskCompletionSource<WindowDestroyed>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = events.Subscribe<WindowDestroyed>(value =>
        {
            if (value.Handle == fixture.Handle) destroyed.TrySetResult(value);
        });
        if (!monitor.Start())
        {
            Assert.Inconclusive("WinEvent hooks are unavailable.");
            return;
        }

        Assert.IsTrue(User32.PostMessage(fixture.Handle, User32.WmClose, 0, 0));
        var closed = await destroyed.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.IsTrue(closed.LastVisibleBounds is { Width: > 0, Height: > 0 });
    }

    private EventManager CreateEvents() => new(exception => _errors.Enqueue(exception));
}
