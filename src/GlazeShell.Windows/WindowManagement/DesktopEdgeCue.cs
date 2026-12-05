using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

/// <summary>A click-through per-pixel-alpha visual; no XAML background, frame or region to clip the animation.</summary>
public sealed class DesktopEdgeCue : IDisposable
{
    private const uint Layered = 0x0008_0000;
    private const uint Transparent = 0x0000_0020;
    private const uint Popup = 0x8000_0000;
    private const uint UsePerPixelAlpha = 2;

    private nint _handle;
    private nint _dc;
    private nint _bitmap;
    private nint _originalBitmap;
    private nint _pixels;
    private int[] _buffer = [];
    private int _width;
    private int _height;
    private double _scale;
    private bool _visible;

    public nint Handle => _handle;
    public bool IsVisible => _visible;

    // Position and bitmap size are fixed for the duration of a cue. Only pixels change while it grows.
    public bool ShowFrame(PixelRect screen, PixelRect work, int direction, bool createDesktop,
        double progress, uint baseColor, uint accent, uint foreground)
    {
        if (!_visible)
        {
            var monitor = User32.MonitorFromPoint(new Point
            {
                X = screen.X + screen.Width / 2,
                Y = screen.Y + screen.Height / 2,
            }, User32.MonitorDefaultToNearest);
            _scale = Shcore.GetDpiForMonitor(monitor, Shcore.MdTEffectiveDpi, out var dpi, out _) == 0 && dpi > 0
                ? dpi / 96d : 1;
        }

        var width = Math.Clamp((int)Math.Round(64 * _scale), 1, screen.Width);
        var height = Math.Clamp((int)Math.Round(88 * _scale), 1, work.Height);
        var x = direction < 0 ? screen.X : screen.X + screen.Width - width;
        var y = work.Y + (work.Height - height) / 2;
        _handle = _handle != 0 ? _handle : User32.CreateWindowExW(
            (uint)(User32.WsExToolWindow | User32.WsExTopmost | User32.WsExNoActivate) | Layered | Transparent,
            "STATIC", string.Empty, Popup, x, y, width, height, 0, 0, 0, 0);
        if (_handle == 0 || !EnsureBitmap(width, height)) return false;

        RenderPixels(_buffer, width, height, _scale, direction, createDesktop, progress, baseColor, accent, foreground);
        Marshal.Copy(_buffer, 0, _pixels, _buffer.Length);

        var destination = new Point { X = x, Y = y };
        var source = new Point();
        var size = new Point { X = width, Y = height };
        var blend = new BlendFunction { Operation = 0, Flags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
        if (!UpdateLayeredWindow(_handle, 0, ref destination, ref size, _dc, ref source, 0, ref blend, UsePerPixelAlpha))
            return false;

        if (!_visible)
        {
            OverlayWindow.ShowWithoutActivation(_handle);
            _visible = true;
        }
        return true;
    }

    internal static void RenderPixels(int[] output, int width, int height, double scale, int direction,
        bool createDesktop, double progress, uint baseColor, uint accent, uint foreground)
    {
        // Start as a little bead near the edge; expand inward into a soft, directional droplet.
        var buttonX = 8 + 20 * progress;
        var halfWidth = 4.5 + 13.5 * progress;
        var halfHeight = 5.5 + 24.5 * progress;
        var radius = halfWidth;
        var iconProgress = Math.Clamp((progress - 0.28) / 0.60, 0, 1);
        var iconRadius = 3 + 4 * iconProgress;
        var iconStroke = 1.18;
        var alias = 0.62 / scale;

        for (var y = 0; y < height; y++)
        {
            var dy = (y + 0.5 - height / 2d) / scale;
            var anchor = (1 - 0.55 * progress) * 4 * Math.Exp(-(dy * dy) / (halfWidth * halfWidth));
            for (var x = 0; x < width; x++)
            {
                var physicalX = direction < 0 ? x : width - x - 1;
                var dx = (physicalX + 0.5) / scale - buttonX;
                var qx = Math.Abs(dx + anchor) - halfWidth + radius;
                var qy = Math.Abs(dy) - halfHeight + radius;
                var px = Math.Max(0, qx);
                var py = Math.Max(0, qy);
                var distance = Math.Sqrt(px * px + py * py) + Math.Min(0, Math.Max(qx, qy)) - radius;
                var alpha = Coverage(distance, alias);
                var shadow = 0.24 * Math.Clamp(1 - (distance + 0.5) / 7, 0, 1);
                var rim = Coverage(Math.Abs(distance + 0.75) - 0.65, alias);
                var tint = 0.13 + 0.12 * Math.Clamp(0.5 - dy / (2 * halfHeight), 0, 1) + 0.60 * rim;
                var iconDistance = createDesktop
                    ? Math.Min(Math.Sqrt(Math.Pow(Math.Max(0, Math.Abs(dx) - iconRadius), 2) + dy * dy),
                        Math.Sqrt(dx * dx + Math.Pow(Math.Max(0, Math.Abs(dy) - iconRadius), 2)))
                    : ChevronDistance(dx, dy, iconRadius);
                var icon = iconProgress * Coverage(iconDistance - iconStroke, alias);
                var composedAlpha = alpha + shadow * (1 - alpha);
                if (composedAlpha <= 0)
                {
                    output[y * width + x] = 0;
                    continue;
                }

                int Channel(int shift)
                {
                    var color = ((baseColor >> shift) & 255) * (1 - tint) + ((accent >> shift) & 255) * tint;
                    return (int)Math.Round(alpha * (color * (1 - icon) + ((foreground >> shift) & 255) * icon));
                }

                // UpdateLayeredWindow consumes premultiplied BGRA, not straight alpha.
                output[y * width + x] = ((int)Math.Round(255 * composedAlpha) << 24) |
                    (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
            }
        }
    }

    private static double Coverage(double distance, double alias) =>
        Math.Clamp(0.5 - distance / (2 * alias), 0, 1);

    private static double ChevronDistance(double x, double y, double radius)
    {
        // Left and right share the same outward-facing geometry; the right frame is mirrored above.
        y = Math.Abs(y);
        var run = 0.8 * radius;
        var t = Math.Clamp(((x + run / 2) * run + y * radius) / (run * run + radius * radius), 0, 1);
        var dx = x + run / 2 - t * run;
        var dy = y - t * radius;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public void Hide()
    {
        if (_visible) OverlayWindow.HideWithoutActivation(_handle);
        _visible = false;
    }

    private bool EnsureBitmap(int width, int height)
    {
        if (_bitmap != 0 && width == _width && height == _height) return true;
        ReleaseBitmap();
        if (_dc == 0) _dc = Gdi32.CreateCompatibleDC(0);
        if (_dc == 0) return false;

        var header = new Gdi32.BitmapInfoHeader
        {
            Size = Gdi32.BitmapInfoHeaderSize,
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32,
        };
        _bitmap = CreateDIBSection(_dc, ref header, 0, out _pixels, 0, 0);
        if (_bitmap == 0 || _pixels == 0)
        {
            ReleaseBitmap();
            return false;
        }
        _originalBitmap = Gdi32.SelectObject(_dc, _bitmap);
        if (_originalBitmap == 0 || _originalBitmap == -1)
        {
            _originalBitmap = 0;
            ReleaseBitmap();
            return false;
        }
        _width = width;
        _height = height;
        _buffer = new int[width * height];
        return true;
    }

    private void ReleaseBitmap()
    {
        if (_originalBitmap != 0) _ = Gdi32.SelectObject(_dc, _originalBitmap);
        if (_bitmap != 0) _ = Gdi32.DeleteObject(_bitmap);
        _originalBitmap = _bitmap = _pixels = 0;
    }

    public void Dispose()
    {
        Hide();
        if (_handle != 0) _ = User32.DestroyWindow(_handle);
        _handle = 0;
        ReleaseBitmap();
        if (_dc != 0) _ = Gdi32.DeleteDC(_dc);
        _dc = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlendFunction
    {
        internal byte Operation;
        internal byte Flags;
        internal byte SourceConstantAlpha;
        internal byte AlphaFormat;
    }

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, ref Gdi32.BitmapInfoHeader info,
        uint usage, out nint bits, nint section, uint offset);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint destinationDc, ref Point destination,
        ref Point size, nint sourceDc, ref Point source, int colorKey, ref BlendFunction blend, uint flags);
}
