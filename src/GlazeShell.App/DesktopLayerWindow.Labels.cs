using GlazeShell.App.Presentation;
using GlazeShell.Core.Theming;
using GlazeShell.Windows.SystemStatus;
using global::Windows.Foundation;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage;
using global::Windows.UI;

namespace GlazeShell.App;

public sealed partial class DesktopLayerWindow
{
    private sealed record LabelSample(byte[] Pixels, int Width, int Height, double X, double Y,
        double ImageWidth, double ImageHeight, bool Tiled)
    {
        internal void Read(double x, double y, GlazeColor matte, Span<byte> pixel)
        {
            var u = (x - X) / ImageWidth;
            var v = (y - Y) / ImageHeight;
            if (Tiled)
            {
                u -= Math.Floor(u);
                v -= Math.Floor(v);
            }
            if (u is >= 0 and < 1 && v is >= 0 and < 1)
            {
                var index = ((int)(v * Height) * Width + (int)(u * Width)) * 4;
                var alpha = Pixels[index + 3] / 255.0;
                pixel[0] = (byte)Math.Round(Pixels[index] * alpha + matte.B * (1 - alpha));
                pixel[1] = (byte)Math.Round(Pixels[index + 1] * alpha + matte.G * (1 - alpha));
                pixel[2] = (byte)Math.Round(Pixels[index + 2] * alpha + matte.R * (1 - alpha));
            }
            else
            {
                pixel[0] = matte.B;
                pixel[1] = matte.G;
                pixel[2] = matte.R;
            }
            pixel[3] = 255;
        }
    }

    private GlazeColor _labelBase = new(32, 32, 32);
    private GlazeColor _darkLabel = GlazeColor.Black;
    private GlazeColor _lightLabel = GlazeColor.White;
    private LabelSample? _labelSample;

    private void RefreshDesktopLabelPalette()
    {
        static GlazeColor Core(Color color) => new(color.R, color.G, color.B);
        var light = _themes.GetDesktopStripColors(1);
        var dark = _themes.GetDesktopStripColors(0);
        _darkLabel = Core(light.Primary);
        _lightLabel = Core(dark.Primary);
    }

    private void RefreshDesktopLabels()
    {
        if (IconsHost.ItemsPanelRoot is DesktopTilePanel panel) panel.LoadVisibleIcons();
    }

    private void UpdateDesktopLabel(DesktopIconViewModel icon, Rect area)
    {
        if (_themes.HighContrast)
        {
            icon.SetLabelForeground(_darkLabel);
            return;
        }

        var foreground = DesktopLabelContrast.Resolve(new(_labelBase, _labelBase, _labelBase), _darkLabel, _lightLabel);
        if (_labelSample is { } sample && _wallpaperState is { } state)
        {
            const int columns = 7, rows = 5;
            Span<byte> pixels = stackalloc byte[columns * rows * 4];
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < columns; x++)
            {
                var sx = (IconsHost.Margin.Left + area.X + area.Width * (x + .5) / columns) * state.Scale;
                var sy = (IconsHost.Margin.Top + area.Y + area.Height * (y + .5) / rows) * state.Scale;
                sample.Read(sx, sy, _labelBase, pixels.Slice((y * columns + x) * 4, 4));
            }
            foreground = DesktopLabelContrast.ResolveSamples(pixels, _darkLabel, _lightLabel);
        }
        icon.SetLabelForeground(foreground);
    }

    private async Task LoadDesktopLabelSampleAsync(WallpaperState state, string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var sourceWidth = (double)decoder.PixelWidth;
            var sourceHeight = (double)decoder.PixelHeight;
            if (sourceWidth < 1 || sourceHeight < 1 || _closed || _wallpaperState != state) return;
            var factor = Math.Min(1, 320 / Math.Max(sourceWidth, sourceHeight));
            var width = Math.Max(1, (int)Math.Round(sourceWidth * factor));
            var height = Math.Max(1, (int)Math.Round(sourceHeight * factor));
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
                new BitmapTransform { ScaledWidth = (uint)width, ScaledHeight = (uint)height },
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
            if (_closed || _wallpaperState != state) return;

            var surface = state.Surface;
            var x = (double)(surface.X - state.Monitor.X);
            var y = (double)(surface.Y - state.Monitor.Y);
            var w = (double)surface.Width;
            var h = (double)surface.Height;
            var mode = state.Appearance.Placement;
            if (mode == WallpaperPlacement.Tile)
            {
                w = sourceWidth;
                h = sourceHeight;
            }
            else if (mode != WallpaperPlacement.Stretch)
            {
                var k = mode switch
                {
                    WallpaperPlacement.Center => 1,
                    WallpaperPlacement.Fit => Math.Min(w / sourceWidth, h / sourceHeight),
                    _ => Math.Max(w / sourceWidth, h / sourceHeight)
                };
                x += (w - sourceWidth * k) / 2;
                y += (h - sourceHeight * k) / 2;
                w = sourceWidth * k;
                h = sourceHeight * k;
            }
            _labelSample = new(pixels.DetachPixelData(), width, height, x, y, w, h, mode == WallpaperPlacement.Tile);
            RefreshDesktopLabels();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            System.Runtime.InteropServices.COMException or ArgumentException or OverflowException)
        {
            System.Diagnostics.Trace.WriteLine(exception);
        }
    }
}
