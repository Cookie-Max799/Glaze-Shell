using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using DrawingPointF = System.Drawing.PointF;
using DrawingRectF = System.Drawing.RectangleF;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private LayeredDockArtwork? _recycleMotionArtwork;
    private UiFrameLoop? _recycleMotionFrames;

    private readonly record struct RecycleVisual((int X, int Y) Drop, (int X, int Y) Mouth,
        byte[] Pixels, int Width, int Height, double Scale);

    private RecycleVisual? CaptureRecycleVisual((int X, int Y) drop)
    {
        if (_themes.ReduceMotion || _closed || _deviceScale <= 0) return null;
        try
        {
            var mouth = drop;
            for (var index = 0; index < ViewModel.Items.Count; index++)
            {
                if (TileAt(index) is not { ActualWidth: > 0, ActualHeight: > 0 } tile ||
                    tile.DataContext is not DockItemViewModel { IsTrash: true }) continue;
                var point = tile.TransformToVisual(Root)
                    .TransformPoint(new Point(tile.ActualWidth * .5, tile.ActualHeight * .42));
                mouth = (_appliedPlacement.X + (int)Math.Round(point.X * _deviceScale),
                    _appliedPlacement.Y + (int)Math.Round(point.Y * _deviceScale));
                break;
            }

            if (DesktopFileDrag.Icon is { PixelWidth: > 0 and <= 256, PixelHeight: > 0 and <= 256 } icon)
                return new RecycleVisual(drop, mouth, icon.PixelBuffer.ToArray(), icon.PixelWidth, icon.PixelHeight, _deviceScale);

            using var fallback = DesktopDragArtwork.CreateFallback();
            var buffer = new global::Windows.Storage.Streams.Buffer((uint)(fallback.PixelWidth * fallback.PixelHeight * 4));
            buffer.Length = buffer.Capacity;
            fallback.CopyToBuffer(buffer);
            return new RecycleVisual(drop, mouth, buffer.ToArray(), fallback.PixelWidth, fallback.PixelHeight, _deviceScale);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: could not read recycle animation artwork. {exception.GetType().Name}");
            return null;
        }
    }

    private void PlayRecycleMotion(RecycleVisual? snapshot)
    {
        if (snapshot is not { } visual || _closed || _themes.ReduceMotion || _reveal < 0.9 ||
            _nativeHiddenForHandoff || _taskViewHidden) return;
        try
        {
            StopRecycleMotion();
            var scale = Math.Clamp(visual.Scale, .75, 4);
            var iconHeight = 46 * scale;
            var iconWidth = iconHeight * Math.Clamp((double)visual.Width / visual.Height, .5, 1.4);
            var startX = visual.Drop.X - iconWidth / 2;
            var startY = Math.Min(visual.Drop.Y, visual.Mouth.Y) - iconHeight - 23 * scale;
            var left = (int)Math.Floor(Math.Min(startX, visual.Mouth.X)) - 2;
            var top = (int)Math.Floor(startY) - 2;
            var width = (int)Math.Ceiling(Math.Max(startX + iconWidth, visual.Mouth.X)) - left + 2;
            var height = visual.Mouth.Y - top + 3;
            if (width is <= 0 or > 480 || height is <= 0 or > 480) return;

            var origin = new DrawingRectF((float)startX, (float)startY, (float)iconWidth, (float)iconHeight);
            var mouth = new DrawingPointF(visual.Mouth.X, visual.Mouth.Y);
            var picture = new WindowPreviewFrame(visual.Width, visual.Height, visual.Pixels);
            var layer = _recycleMotionArtwork = new LayeredDockArtwork(_hwnd, clickThrough: true);
            var startedAt = Stopwatch.GetTimestamp();
            _recycleMotionFrames = new UiFrameLoop(DispatcherQueue, Render, fallbackIntervalMs: 16);
            _recycleMotionFrames.Start();
            Render();

            void Render()
            {
                try
                {
                    var t = UiFrameLoop.Progress(startedAt, RecycleGenieMotion.DurationMs);
                    if (_closed || _nativeHiddenForHandoff || _taskViewHidden || t >= 1)
                    {
                        StopRecycleMotion();
                        return;
                    }
                    if (!layer.PresentGenie(origin, mouth, picture, t)) StopRecycleMotion();
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    Trace.WriteLine($"GlazeShell.Dock: recycle animation could not render. {exception.GetType().Name}");
                    StopRecycleMotion();
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: could not start recycle animation. {exception.GetType().Name}");
            StopRecycleMotion();
        }
    }

    private void StopRecycleMotion()
    {
        _recycleMotionFrames?.Stop();
        _recycleMotionFrames = null;
        _recycleMotionArtwork?.Dispose();
        _recycleMotionArtwork = null;
    }
}
