using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private IDisposable? _nativeMinimizeSubscription;
    private IDisposable? _nativeMinimizeForegroundSubscription;
    private IDisposable? _nativeDestroySubscription;
    private IDisposable? _nativeHideSubscription;
    private DispatcherQueueTimer? _nativeGenieWarmTimer;
    private WindowInfo? _nativeMinimizeForeground;
    private long _nativeMinimizePrewarmAt;
    private readonly DockNativeMinimizeGate _nativeMinimizeGate = new();
    private long _nativeMinimizeEpoch;

    private void SubscribeNativeDockMinimize(IEventManager events)
    {
        var warmTimer = _nativeGenieWarmTimer = DispatcherQueue.CreateTimer();
        warmTimer.Interval = TimeSpan.FromMilliseconds(900);
        warmTimer.IsRepeating = false;
        warmTimer.Tick += (_, _) =>
        {
            if (_nativeMinimizeForeground is { } foreground && MayAnimateNativeMinimize() &&
                !OverlayWindow.IsLeftButtonDown()) WarmNativeDockGenie(foreground);
        };
        _nativeMinimizeSubscription = events.Subscribe<WindowMinimizeStarted>(started =>
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => OnNativeMinimizeStarted(started)));
        _nativeHideSubscription = events.Subscribe<ForegroundWindowHidden>(hidden =>
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => PlayHiddenCloseAsync(hidden)));
        _nativeDestroySubscription = events.Subscribe<WindowDestroyed>(destroyed =>
        {
            if (destroyed.LastVisibleBounds is null && Volatile.Read(ref _dockGenieCompletion) is null) return;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
            {
                if (_dockGenieIdentity.Handle == destroyed.Handle && _dockGenieIdentity.ThreadId == destroyed.ThreadId)
                    DisposeDockMinimizeMotion();
                if (destroyed.LastVisibleBounds is { } bounds) PlayNativeCloseAsync(destroyed, bounds);
            });
        });
        _nativeMinimizeForegroundSubscription = events.Subscribe<ForegroundWindowChanged>(changed =>
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_closed) return;
                if (_hwnd != 0 && _dockWidth > 0 && _reveal > 0.01)
                {
                    // A real foreground change need not wait for the idle cursor poll.
                    UpdateForegroundState();
                    UpdateReveal();
                }
                _nativeMinimizeForeground = changed.Window is { Type: WindowType.Application, ProcessId: > 0 } candidate &&
                    candidate.State != WindowState.Minimized ? candidate : null;
                _nativeMinimizePrewarmAt = Environment.TickCount64 + 750;
                warmTimer.Stop();
                if (_nativeMinimizeForeground is not null && MayAnimateNativeMinimize()) warmTimer.Start();
            }));
    }

    private void DetachNativeDockMinimize()
    {
        _nativeMinimizeSubscription?.Dispose();
        _nativeMinimizeForegroundSubscription?.Dispose();
        _nativeDestroySubscription?.Dispose();
        _nativeHideSubscription?.Dispose();
        _nativeGenieWarmTimer?.Stop();
        _nativeGenieWarmTimer = null;
        _nativeMinimizeForeground = null;
        _nativeMinimizeEpoch++;
    }

    private bool MayAnimateNativeMinimize() =>
        !_closed && !_themes.ReduceMotion && !_taskViewHidden && !_overviewVisible &&
        !_windowSwitch.Pending && !FileDragActive;

    private void IgnoreDockInitiatedMinimize(WindowInfo window) =>
        _nativeMinimizeGate.MarkDockRequest(window.Id, window.ProcessId, unchecked((uint)Environment.TickCount));

    private async void OnNativeMinimizeStarted(WindowMinimizeStarted started)
    {
        var window = started.Window;
        if (window is not { Type: WindowType.Application, ProcessId: > 0 } ||
            !_nativeMinimizeGate.TryAccept(window.Id, window.ProcessId, started.EventTime,
                unchecked((uint)Environment.TickCount)))
            return;

        if (!MayAnimateNativeMinimize() || !TryReadGenieIdentity(window, out var identity))
            return;

        var epoch = ++_nativeMinimizeEpoch;
        var visibleBounds = OverlayWindow.TryGetWindowBounds(identity.Handle, out var bounds) ? bounds :
            started.LastVisibleBounds is { } last ? new PixelRect(last.X, last.Y, last.Width, last.Height) : (PixelRect?)null;
        try
        {
            if (!TryGetNativeGenieTarget(window, out var target)) return;
            var frame = ReadWarmGenieFrame(identity, visibleBounds);
            while (frame is null && !DesktopThumbnail.IsMinimizedSource(identity.Handle))
            {
                if (!CanStillAnimate()) return;
                await Task.Delay(8);
                frame = ReadWarmGenieFrame(identity, visibleBounds);
            }

            if (CanStillAnimate()) await PlayNativeDockGenieAsync(identity, target, started.EventTime, frame, visibleBounds);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native minimize capture skipped. {exception.GetType().Name}");
        }

        bool CanStillAnimate() => epoch == _nativeMinimizeEpoch && MayAnimateNativeMinimize() &&
            identity.Exists && DockNativeMinimizeGate.MillisecondsRemaining(started.EventTime,
                unchecked((uint)Environment.TickCount)) > 0;
    }

    private void WarmNativeDockMinimizeAtCursor(int x, int y)
    {
        var now = Environment.TickCount64;
        if (now < _nativeMinimizePrewarmAt || _nativeMinimizeForeground is not { } active ||
            !MayAnimateNativeMinimize() ||
            OverlayWindow.IsLeftButtonDown() ||
            !OverlayWindow.TryGetForegroundWindow(out var window, out var processId) ||
            processId != active.ProcessId ||
            !string.Equals(active.Id, window.ToString("X", System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase) ||
            !OverlayWindow.TryGetWindowBounds(window, out var bounds))
            return;

        var scale = OverlayWindow.GetScaleFactor(window);
        var caption = (int)Math.Ceiling(56 * scale);
        var buttons = (int)Math.Ceiling(180 * scale);
        var nearCaption = y >= bounds.Y && y < bounds.Y + caption &&
            x >= bounds.X + Math.Max(0, bounds.Width - buttons) && x < bounds.X + bounds.Width;
        var overDock = _reveal >= .9 && x >= _dockLeft && x < _dockLeft + _dockWidth &&
            y >= _dockTop && y < _dockTop + _dockHeight;
        // Maximizing or going full screen can change the rectangle without changing focus.
        // Refresh on geometry changes even when there is no visible caption.
        if (_nativeGenieCapture is { } capture && capture.Identity.Handle == window && bounds == capture.Bounds &&
            (!nearCaption && !overDock || now - capture.At < 4000)) return;

        _nativeMinimizePrewarmAt = now + 750;
        WarmNativeDockGenie(active);
    }
}
