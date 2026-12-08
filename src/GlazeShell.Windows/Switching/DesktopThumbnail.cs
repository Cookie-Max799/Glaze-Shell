using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

public sealed class DesktopThumbnail : IDisposable
{
    private nint _handle;
    private Size _sourceSize;
    private (PixelRect Full, PixelRect Visible, byte Opacity)? _lastUpdate;

    private DesktopThumbnail(nint handle) => _handle = handle;

    public static bool IsMinimizedSource(nint source) =>
        User32.IsWindowVisible(source) && User32.IsIconic(source) &&
        Dwmapi.DwmGetWindowAttribute(source, Dwmapi.DwmwaCloaked, out var cloak, sizeof(int)) >= 0 && cloak == 0;

    public static bool CanUseLiveSource(nint source) =>
        User32.IsWindowVisible(source) && !User32.IsIconic(source) && !User32.IsHungAppWindow(source) &&
        Dwmapi.DwmGetWindowAttribute(source, Dwmapi.DwmwaCloaked, out var cloak, sizeof(int)) >= 0 && cloak == 0;

    public static DesktopThumbnail? TryCreate(nint destination, nint source, int x, int y, int width, int height, byte opacity = byte.MaxValue, bool fit = true)
    {
        if (width <= 0 || height <= 0 || DwmRegisterThumbnail(destination, source, out var handle) < 0)
        {
            return null;
        }

        var thumbnail = new DesktopThumbnail(handle);

        if (DwmQueryThumbnailSourceSize(handle, out thumbnail._sourceSize) < 0 ||
            thumbnail._sourceSize.Width <= 0 || thumbnail._sourceSize.Height <= 0)
        {
            thumbnail.Dispose();
            return null;
        }
        if (thumbnail.UpdateBounds(x, y, width, height, opacity, fit))
        {
            return thumbnail;
        }

        thumbnail.Dispose();
        return null;
    }

    public bool UpdateBounds(int x, int y, int width, int height, byte opacity = byte.MaxValue, bool fit = true)
    {
        if (_handle == 0 || width <= 0 || height <= 0)
        {
            return false;
        }

        var bounds = new PixelRect(x, y, width, height);
        if (fit)
        {
            bounds = GetFittedBounds(bounds);
        }
        return UpdateClippedBounds(bounds, bounds, opacity);
    }

    public double AspectRatio => _sourceSize.Width / (double)_sourceSize.Height;

    public bool RefreshSourceSize()
    {
        if (_handle == 0 || DwmQueryThumbnailSourceSize(_handle, out var size) < 0 ||
            size.Width <= 0 || size.Height <= 0)
        {
            return false;
        }

        if (size.Width != _sourceSize.Width || size.Height != _sourceSize.Height)
        {
            _sourceSize = size;
            _lastUpdate = null;
        }
        return true;
    }

    public PixelRect GetFittedBounds(PixelRect bounds)
    {
        var scale = Math.Min((double)bounds.Width / _sourceSize.Width, (double)bounds.Height / _sourceSize.Height);
        var width = Math.Max(1, (int)(_sourceSize.Width * scale));
        var height = Math.Max(1, (int)(_sourceSize.Height * scale));
        return new PixelRect(bounds.X + (bounds.Width - width) / 2,
            bounds.Y + (bounds.Height - height) / 2, width, height);
    }

    public bool UpdateClippedBounds(PixelRect full, PixelRect visible, byte opacity)
    {
        if (_handle == 0 || full.Width <= 0 || full.Height <= 0)
        {
            return false;
        }

        var next = (full, visible, opacity);
        if (_lastUpdate == next || (opacity == 0 && _lastUpdate is { Opacity: 0 }))
        {
            return true;
        }

        if (opacity == 0 || visible.Width <= 0 || visible.Height <= 0)
        {
            var hidden = new ThumbnailProperties { Flags = 0x8, Visible = false };
            if (DwmUpdateThumbnailProperties(_handle, in hidden) < 0) return false;
            _lastUpdate = (full, visible, 0);
            return true;
        }

        var left = (visible.X - full.X) * (double)_sourceSize.Width / full.Width;
        var top = (visible.Y - full.Y) * (double)_sourceSize.Height / full.Height;
        var right = (visible.X + visible.Width - full.X) * (double)_sourceSize.Width / full.Width;
        var bottom = (visible.Y + visible.Height - full.Y) * (double)_sourceSize.Height / full.Height;
        var properties = new ThumbnailProperties
        {
            Flags = 0x1 | 0x2 | 0x4 | 0x8,
            Destination = new Rect { Left = visible.X, Top = visible.Y, Right = visible.X + visible.Width, Bottom = visible.Y + visible.Height },
            Source = new Rect { Left = (int)left, Top = (int)top,
                Right = Math.Min(_sourceSize.Width, (int)Math.Ceiling(right)),
                Bottom = Math.Min(_sourceSize.Height, (int)Math.Ceiling(bottom)) },
            Visible = opacity != 0 && visible.Width > 0 && visible.Height > 0,
            Opacity = opacity,
        };

        if (DwmUpdateThumbnailProperties(_handle, in properties) < 0)
        {
            return false;
        }

        _lastUpdate = next;
        return true;
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);

        if (handle != 0)
        {
            _ = DwmUnregisterThumbnail(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbnailProperties
    {
        public uint Flags;
        public Rect Destination;
        public Rect Source;
        public byte Opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool Visible;
        [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size
    {
        public int Width;
        public int Height;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmRegisterThumbnail(nint destination, nint source, out nint thumbnail);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmQueryThumbnailSourceSize(nint thumbnail, out Size size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmUpdateThumbnailProperties(nint thumbnail, in ThumbnailProperties properties);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmUnregisterThumbnail(nint thumbnail);
}
