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

    private async void PlayNativeCloseAsync(WindowDestroyed destroyed, Rectangle bounds)
    {
        if (!CanAnimateWindowMotion ||
            unchecked((uint)Environment.TickCount - destroyed.EventTime) > 180) return;

        if (PreviewWindowIdentity.Read(destroyed.Handle).ThreadId == destroyed.ThreadId)
            await Task.Delay(16);
        if (!CanAnimateWindowMotion || PreviewWindowIdentity.Read(destroyed.Handle).ThreadId != 0 ||
            bounds.Width <= 0 || bounds.Height <= 0 ||
            (long)bounds.Width * bounds.Height > WindowGenieMotion.MaximumPixels) return;

        if (_dockGenieIdentity.Handle == destroyed.Handle && _dockGenieIdentity.ThreadId == destroyed.ThreadId)
            DisposeDockMinimizeMotion();
        StopNativeCloseMotion();

        try
        {
            var frame = CreateColdGenieFrame(new PixelRect(bounds.X, bounds.Y, bounds.Width, bounds.Height)).Frame;
            var layer = _closeMotionLayer = new LayeredDockArtwork(_hwnd, clickThrough: true);
            var started = Stopwatch.GetTimestamp();
            _closeMotionFrames = new UiFrameLoop(DispatcherQueue, Render, fallbackIntervalMs: 16);
            _closeMotionFrames.Start();
            Render();

            void Render()
            {
                var progress = UiFrameLoop.Progress(started, 175);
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
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    StopNativeCloseMotion();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            StopNativeCloseMotion();
            Trace.WriteLine($"GlazeShell.Dock: window close motion skipped. {exception.GetType().Name}");
        }
    }

    private void StopNativeCloseMotion()
    {
        _closeMotionFrames?.Stop();
        _closeMotionFrames = null;
        _closeMotionLayer?.Dispose();
        _closeMotionLayer = null;
    }
}
