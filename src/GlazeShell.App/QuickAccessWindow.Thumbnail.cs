using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private async Task RefreshWindowPreviewAsync(int number)
    {
        if (_closed || !IsOpenOrOpening || CurrentSlot is not { } slot || slot.Number != number ||
            !_slotWindows.TryGetValue(number, out var saved)) return;

        if (!saved.Identity.Exists || !saved.Identity.AllowsSnapshot)
        {
            _livePreview?.Dispose();
            _livePreview = null;
            SnapshotImage.Source = null;
            PreviewStatus.Text = saved.Identity.Exists ? "Это окно защищено от захвата." : "Окно закрыто.";
            _previewTimer?.Stop();
            PreviewWindowChoices.Children.Clear();
            PreviewWindowChoices.Children.Add(ShelfButton("Обновить окна", () => _ = ActivateShelfSelectionAsync()));
            return;
        }

        if (DesktopThumbnail.CanUseLiveSource(saved.Identity.Handle))
        {
            var bounds = ScaledBounds(PreviewHost);
            var view = ScaledBounds(ShelfViewport);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            _livePreview ??= DesktopThumbnail.TryCreate(WinRT.Interop.WindowNative.GetWindowHandle(this),
                saved.Identity.Handle, bounds.X, bounds.Y, bounds.Width, bounds.Height, opacity: 0);
            if (_livePreview is { } live && live.RefreshSourceSize())
            {
                var fit = live.GetFittedBounds(bounds);
                var scale = PreviewHost.XamlRoot?.RasterizationScale ?? _previewScale;
                _nativeFitSize = new Size(fit.Width / scale, fit.Height / scale);
                var zoomBounds = _windowZoom.Apply(new System.Drawing.Rectangle(fit.X, fit.Y, fit.Width, fit.Height),
                    new System.Drawing.Rectangle(bounds.X, bounds.Y, bounds.Width, bounds.Height));
                var full = new PixelRect(zoomBounds.X, zoomBounds.Y, zoomBounds.Width, zoomBounds.Height);
                var clipped = ClipThumbnail(full, ClipThumbnail(bounds, view));
                var opacity = (byte)Math.Clamp(Math.Round(Root.Opacity * 255), 0, 255);
                if (live.UpdateClippedBounds(full, clipped, opacity))
                {
                    SnapshotImage.Source = null;
                    PreviewStatus.Text = "";
                    return;
                }
            }
        }

        _livePreview?.Dispose();
        _livePreview = null;
        var now = Environment.TickCount64;
        if (_snapshotBusy || now < _nextSnapshot) return;
        _nextSnapshot = now + 900;
        _snapshotBusy = true;
        var version = _previewVersion;
        try
        {
            var image = await Task.Run(() => DesktopThumbnail.IsMinimizedSource(saved.Identity.Handle)
                ? WindowPreviewFrame.CaptureMinimizedPreview(saved.Identity)
                : WindowPreviewFrame.Capture(saved.Identity));
            if (!StillPreviewing(slot, version) || !saved.Identity.AllowsSnapshot) return;
            if (image is null)
            {
                SnapshotImage.Source = null;
                PreviewStatus.Text = "Windows не отдаёт кадр этого окна.";
                return;
            }

            var bitmap = new WriteableBitmap(image.Width, image.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(image.Bgra);
            bitmap.Invalidate();
            SnapshotImage.Source = bitmap;
            UpdateSnapshotZoom();
            PreviewStatus.Text = "";
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { if (StillPreviewing(slot, version)) PreviewStatus.Text = "Кадр окна недоступен."; }
        finally { _snapshotBusy = false; }
    }

    private PixelRect ScaledBounds(FrameworkElement element)
    {
        var bounds = element.TransformToVisual(Root).TransformBounds(
            new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var scale = element.XamlRoot?.RasterizationScale ?? _previewScale;
        var left = (int)Math.Round(bounds.X * scale);
        var top = (int)Math.Round(bounds.Y * scale);
        var right = (int)Math.Round((bounds.X + bounds.Width) * scale);
        var bottom = (int)Math.Round((bounds.Y + bounds.Height) * scale);
        return new(left, top, right - left, bottom - top);
    }

    private static PixelRect ClipThumbnail(PixelRect image, PixelRect viewport)
    {
        var left = Math.Max(image.X, viewport.X);
        var top = Math.Max(image.Y, viewport.Y);
        var right = Math.Min(image.X + image.Width, viewport.X + viewport.Width);
        var bottom = Math.Min(image.Y + image.Height, viewport.Y + viewport.Height);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }
}
