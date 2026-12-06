using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage;
using global::Windows.UI;

namespace GlazeShell.App;

public sealed partial class DesktopLayerWindow
{
    private sealed record WallpaperState(DesktopWallpaperAppearance Appearance, PixelRect Monitor,
        PixelRect Surface, double Scale, DateTime FileChanged);

    private WallpaperState? _wallpaperState;
    private bool _wallpaperQueued;

    private void QueueWallpaperRefresh()
    {
        if (_closed || _wallpaperQueued) return;
        _wallpaperQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _wallpaperQueued = false;
            if (!_closed) UpdateWindowsWallpaper();
        });
    }

    private void UpdateWindowsWallpaper()
    {
        if (_monitorTarget.Target is not { } target) return;
        var bounds = target.Bounds;
        var monitor = new PixelRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        var appearance = DesktopWallpaper.ReadAppearance(monitor);
        var surface = monitor;
        if (appearance.Placement == WallpaperPlacement.Span)
        {
            var displays = _monitors.GetMonitors().Select(display => display.Bounds).Append(bounds).ToArray();
            var left = displays.Min(rect => rect.X);
            var top = displays.Min(rect => rect.Y);
            surface = new PixelRect(left, top, displays.Max(rect => rect.X + rect.Width) - left,
                displays.Max(rect => rect.Y + rect.Height) - top);
        }

        var scale = target.ScaleFactor;
        var path = appearance.Path;
        var fileExists = !string.IsNullOrEmpty(path) && File.Exists(path);
        var state = new WallpaperState(appearance, monitor, surface, scale,
            fileExists ? File.GetLastWriteTimeUtc(path!) : DateTime.MinValue);
        if (_wallpaperState == state) return;
        _wallpaperState = state;
        var color = appearance.Color;
        var background = new Core.Theming.GlazeColor((byte)color, (byte)(color >> 8), (byte)(color >> 16));
        WallpaperSurface.Background = new SolidColorBrush(Color.FromArgb(255, background.R, background.G, background.B));
        var luminance = (fileExists ? DesktopWallpaper.Luminance : null) ?? background.RelativeLuminance;
        var darkLabels = luminance >= 0.30;
        ((SolidColorBrush)Root.Resources["DesktopLabelForeground"]).Color = darkLabels
            ? Color.FromArgb(255, 24, 19, 34) : Color.FromArgb(255, 255, 252, 250);
        ((SolidColorBrush)Root.Resources["DesktopLabelShadow"]).Color = darkLabels
            ? Color.FromArgb(217, 255, 255, 255) : Color.FromArgb(217, 26, 20, 34);
        WallpaperSurface.Clip = new RectangleGeometry
        {
            Rect = new global::Windows.Foundation.Rect(0, 0, monitor.Width / scale, monitor.Height / scale),
        };
        Canvas.SetLeft(WallpaperImage, (surface.X - monitor.X) / scale);
        Canvas.SetTop(WallpaperImage, (surface.Y - monitor.Y) / scale);
        WallpaperImage.Width = surface.Width / scale;
        WallpaperImage.Height = surface.Height / scale;
        WallpaperImage.Stretch = appearance.Placement switch
        {
            WallpaperPlacement.Stretch or WallpaperPlacement.Tile => Stretch.Fill,
            WallpaperPlacement.Fit => Stretch.Uniform,
            WallpaperPlacement.Center => Stretch.None,
            _ => Stretch.UniformToFill,
        };
        WallpaperImage.Source = null;
        if (!fileExists) return;
        if (appearance.Placement == WallpaperPlacement.Tile)
        {
            _ = LoadTiledWallpaperAsync(state, path!);
            return;
        }
        var image = new BitmapImage();
        if (appearance.Placement == WallpaperPlacement.Center)
        {
            image.ImageOpened += (_, _) =>
            {
                if (_wallpaperState != state || !ReferenceEquals(WallpaperImage.Source, image)) return;
                WallpaperImage.Width = image.PixelWidth / scale;
                WallpaperImage.Height = image.PixelHeight / scale;
                Canvas.SetLeft(WallpaperImage, (monitor.Width - image.PixelWidth) / (2 * scale));
                Canvas.SetTop(WallpaperImage, (monitor.Height - image.PixelHeight) / (2 * scale));
            };
        }
        WallpaperImage.Source = image;
        image.UriSource = new Uri(path!, UriKind.Absolute);
    }

    private async Task LoadTiledWallpaperAsync(WallpaperState state, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var source = data.DetachPixelData();
            var sourceWidth = (int)decoder.PixelWidth;
            var sourceHeight = (int)decoder.PixelHeight;
            var width = state.Monitor.Width;
            var height = state.Monitor.Height;
            var pixels = await Task.Run(() =>
            {
                var result = new byte[checked(width * height * 4)];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x += sourceWidth)
                    {
                        Buffer.BlockCopy(source, y % sourceHeight * sourceWidth * 4,
                            result, (y * width + x) * 4, Math.Min(sourceWidth, width - x) * 4);
                    }
                }
                return result;
            });
            if (_closed || _wallpaperState != state) return;
            var image = new WriteableBitmap(width, height);
            using (var buffer = image.PixelBuffer.AsStream()) buffer.Write(pixels);
            image.Invalidate();
            WallpaperImage.Source = image;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or ArgumentException or OverflowException)
        {
            System.Diagnostics.Trace.WriteLine(exception);
        }
    }
}
