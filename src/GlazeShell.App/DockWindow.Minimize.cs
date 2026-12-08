using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private WindowTransitionWindow? _dockMinimizeMotion;
    private Task<DockTransitionFrame?>? _dockMinimizeCapture;
    private bool _dockMinimizeAnimating;

    private async Task AnimateDockMinimizeAsync(Border tile, WindowInfo window, Func<bool> minimize)
    {
        if (_closed || _dockMinimizeAnimating || _dockMinimizeCapture is { IsCompleted: false } ||
            !long.TryParse(window.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rawHandle) ||
            !tile.IsLoaded || tile.ActualWidth <= 0 || tile.ActualHeight <= 0 ||
            !OverlayWindow.TryGetWindowBounds(_hwnd, out var dock))
        {
            return;
        }

        var hwnd = (nint)rawHandle;
        var identity = PreviewWindowIdentity.Read(hwnd);
        if (!identity.Exists || identity.ProcessId != window.ProcessId ||
            !OverlayWindow.IsActiveWindow(hwnd)) return;

        var center = tile.TransformToVisual(Root)
            .TransformPoint(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2));
        var target = new PixelRect(dock.X + (int)Math.Round(center.X * _deviceScale),
            dock.Y + (int)Math.Round(center.Y * _deviceScale), 2, 2);

        _dockMinimizeAnimating = true;
        try
        {
            var capture = _dockMinimizeCapture = Task.Run(() => CaptureDockMinimizeFrame(identity));
            if (await Task.WhenAny(capture, Task.Delay(85)) != capture ||
                await capture is not { } captured || _closed || _taskViewHidden || _overviewVisible ||
                !identity.AllowsSnapshot || !OverlayWindow.IsActiveWindow(hwnd)) return;

            var frame = captured.Frame;
            if (captured.Preview is { } preview) _dockPreviewCache.Remember(identity, preview);
            var bitmap = new WriteableBitmap(frame.Width, frame.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(frame.Bgra);
            bitmap.Invalidate();

            _dockMinimizeMotion ??= new WindowTransitionWindow();
            await _dockMinimizeMotion.PlayAsync(hwnd, target, WindowTransitionKind.MinimizeToDock,
                canLand: () => !_closed && !_taskViewHidden && !_overviewVisible && identity.AllowsSnapshot,
                snapshot: bitmap, dockSource: captured.Bounds, dockMinimize: () => !_closed && !_taskViewHidden && !_overviewVisible &&
                    identity.Exists && OverlayWindow.IsActiveWindow(hwnd) && minimize());
        }
        finally
        {
            _dockMinimizeAnimating = false;
        }
    }

    private static DockTransitionFrame? CaptureDockMinimizeFrame(PreviewWindowIdentity identity)
    {
        try
        {
            return WindowPreviewFrame.CaptureForDockTransition(identity);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private void DisposeDockMinimizeMotion()
    {
        _dockMinimizeMotion?.Close();
        _dockMinimizeMotion = null;
    }
}
