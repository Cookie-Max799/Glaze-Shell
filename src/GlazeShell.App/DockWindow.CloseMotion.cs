using System.Diagnostics;
using System.Drawing;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private LayeredDockArtwork? _closeMotionLayer;
    private UiFrameLoop? _closeMotionFrames;

    private readonly Dictionary<(nint Handle, uint Thread, uint HiddenAt), long> _recentCloseMotions = [];

    private async void PlayNativeCloseAsync(WindowDestroyed destroyed, Rectangle bounds)
    {
        var handle = destroyed.Handle;
        while (CanStartCloseMotion(destroyed.EventTime))
        {
            var identity = PreviewWindowIdentity.Read(handle);
            if (identity.ThreadId == 0 ||
                identity.ThreadId == destroyed.ThreadId && OverlayWindow.IsHiddenWithoutMinimizing(handle))
            {
                PlayCloseMotion(handle, destroyed.ThreadId, destroyed.HiddenAt, bounds);
                return;
            }

            if (identity.ThreadId != destroyed.ThreadId) return;
            await Task.Delay(12);
        }
    }

    private async void PlayHiddenCloseAsync(ForegroundWindowHidden hidden)
    {
        if (!CanStartCloseMotion(hidden.EventTime)) return;
        await Task.Delay(85);

        var identity = new PreviewWindowIdentity(hidden.Handle, hidden.ProcessId, hidden.ThreadId);
        if (CanStartCloseMotion(hidden.EventTime) && identity.Exists &&
            OverlayWindow.IsHiddenWithoutMinimizing(hidden.Handle))
            PlayCloseMotion(hidden.Handle, hidden.ThreadId, hidden.EventTime, hidden.LastVisibleBounds);
    }

    private bool CanStartCloseMotion(uint eventTime) => CanAnimateDockGenie &&
        unchecked((uint)Environment.TickCount - eventTime) <= 220;

    private void PlayCloseMotion(nint handle, uint thread, uint? hiddenAt, Rectangle bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0 ||
            (long)bounds.Width * bounds.Height > WindowGenieMotion.MaximumPixels) return;

        if (hiddenAt is { } time)
        {
            var now = Environment.TickCount64;
            foreach (var old in _recentCloseMotions.Where(pair => now - pair.Value > 750).Select(pair => pair.Key).ToArray())
                _recentCloseMotions.Remove(old);
            if (!_recentCloseMotions.TryAdd((handle, thread, time), now)) return;
        }

        if (_dockGenieIdentity.Handle == handle && _dockGenieIdentity.ThreadId == thread)
            DisposeDockMinimizeMotion();
        StopNativeCloseMotion();
        RememberDockMotionPointer();
        _transitionVisibility.Settle(Environment.TickCount64);

        try
        {
            var placement = new PixelRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
            // For a hidden but still valid HWND, reuse only a matching frame.
            // Destroyed or protected sources use the safe fallback.
            var warm = MatchingCloseFrame(_nativeGenieCapture, handle, thread, placement) ??
                MatchingCloseFrame(_previousNativeGenieCapture, handle, thread, placement);
            var frame = warm ?? CreateColdGenieFrame(placement).Frame;
            var layer = _closeMotionLayer = new LayeredDockArtwork(0, clickThrough: true);
            var started = 0L;
            _closeMotionFrames = new UiFrameLoop(DispatcherQueue, Render, fallbackIntervalMs: 16);
            _closeMotionFrames.Start();
            Render();

            void Render()
            {
                if (!ReferenceEquals(_closeMotionLayer, layer)) return;
                // Start the clock only after presenting the first frame. Native
                // popup/DIB allocation must not eat the visible part of the effect.
                var progress = started == 0 ? 0 : UiFrameLoop.Progress(started, 205);
                if (progress >= 1 || !CanAnimateWindowMotion)
                {
                    StopNativeCloseMotion();
                    return;
                }

                var eased = UiFrameLoop.Ease(progress);
                var scale = (float)(1 - .16 * eased);
                var width = bounds.Width * scale;
                var height = bounds.Height * scale;
                var rect = new RectangleF(bounds.X + (bounds.Width - width) / 2,
                    bounds.Y + (bounds.Height - height) / 2, width, height);
                var opacity = (byte)Math.Round(180 * (1 - eased));
                try
                {
                    if (!layer.PresentGenie(rect, default, frame, 0, opacity))
                        StopNativeCloseMotion();
                    else if (started == 0)
                    {
                        layer.RaiseAboveWindows();
                        started = Stopwatch.GetTimestamp();
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    if (ReferenceEquals(_closeMotionLayer, layer)) StopNativeCloseMotion();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            StopNativeCloseMotion();
            Trace.WriteLine($"GlazeShell.Dock: window close motion skipped. {exception.GetType().Name}");
        }
    }

    private static WindowPreviewFrame? MatchingCloseFrame(WarmGenieCapture? capture, nint handle, uint thread,
        PixelRect placement)
    {
        if (capture is null || capture.Identity.Handle != handle || capture.Identity.ThreadId != thread ||
            Environment.TickCount64 - capture.At > 4000 || capture.Frame is not { IsCompletedSuccessfully: true })
            return null;
        // Do not keep protected snapshot content visible after its owner closed.
        if (!capture.Identity.Exists || !capture.Identity.AllowsSnapshot) return null;
        return capture.Frame.Result is { } frame && SameGeniePlacement(frame.Bounds, placement) ? frame.Frame : null;
    }

    private void StopNativeCloseMotion()
    {
        var frames = _closeMotionFrames;
        var layer = _closeMotionLayer;
        _closeMotionFrames = null;
        _closeMotionLayer = null;
        frames?.Stop();
        layer?.Dispose();
        if (layer is not null)
        {
            _transitionVisibility.Settle(Environment.TickCount64);
            PanelOcclusion.RefreshOnNextCheck();
        }
        CompleteDockWindowMotion();
    }
}
