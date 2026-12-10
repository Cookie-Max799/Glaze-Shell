using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

public readonly record struct PreviewWindowIdentity(nint Handle, uint ProcessId, uint ThreadId)
{
    public static PreviewWindowIdentity Read(nint window)
    {
        var thread = User32.GetWindowThreadProcessId(window, out var process);
        return new PreviewWindowIdentity(window, process, thread);
    }

    public bool Exists => ThreadId != 0 && this == Read(Handle);

    public bool AllowsSnapshot => Exists &&
        WindowPreviewFrame.TryGetDisplayAffinity(Handle, out var affinity) && affinity == 0;

    public bool IsCaptureExcluded =>
        WindowPreviewFrame.TryGetDisplayAffinity(Handle, out var affinity) && affinity != 0;
}

public sealed record DockTransitionFrame(PixelRect Bounds, WindowPreviewFrame Frame, WindowPreviewFrame? Preview);

public sealed record WindowPreviewFrame(int Width, int Height, byte[] Bgra)
{
    private const int MaxEdge = 560;
    private const int TransitionMaxEdge = 1440;
    private const uint RenderFullContent = 2;

    public bool HasTransitionContent()
    {
        if (Width <= 0 || Height <= 0 || (long)Width * Height > Bgra.Length / 4) return false;
        var black = 0;
        var white = 0;
        for (var y = 1; y <= 8; y++)
        for (var x = 1; x <= 8; x++)
        {
            var sampleX = (int)(Width * (long)x / 9);
            var sampleY = (int)(Height * (long)y / 9);
            var offset = (sampleY * Width + sampleX) * 4;
            var blue = Bgra[offset];
            var green = Bgra[offset + 1];
            var red = Bgra[offset + 2];
            if (blue <= 6 && green <= 6 && red <= 6) black++;
            if (blue >= 249 && green >= 249 && red >= 249) white++;
        }
        return black < 61 && white < 61;
    }

    public static WindowPreviewFrame? Capture(PreviewWindowIdentity window) =>
        Capture(window, false, out _, out _);

    public static DockTransitionFrame? CaptureForDockTransition(PreviewWindowIdentity window) =>
        Capture(window, true, out var bounds, out var preview) is { } frame ? new(bounds, frame, preview) : null;

    public static WindowPreviewFrame? CaptureMinimizedPreview(PreviewWindowIdentity window) =>
        Capture(window, false, out _, out _, minimized: true);

    public static DockTransitionFrame? CaptureMinimizedForDockTransition(PreviewWindowIdentity window) =>
        Capture(window, true, out var bounds, out var preview, minimized: true) is { } frame
            ? new(bounds, frame, preview) : null;

    /// <summary>Capture the exact hidden window created for a staged Dock launch.</summary>
    public static DockTransitionFrame? CaptureHiddenForDockTransition(PreviewWindowIdentity window) =>
        Capture(window, true, out var bounds, out var preview, hidden: true) is { } frame
            ? new(bounds, frame, preview) : null;
    private static WindowPreviewFrame? Capture(PreviewWindowIdentity window, bool transition,
        out PixelRect bounds, out WindowPreviewFrame? preview, bool minimized = false, bool hidden = false)
    {
        bounds = default;
        preview = null;
        if (!window.Exists || !TryGetDisplayAffinity(window.Handle, out var affinity) || affinity != 0 ||
            (minimized ? !DesktopThumbnail.IsMinimizedSource(window.Handle) || User32.IsHungAppWindow(window.Handle)
                : hidden ? !IsStagedHidden(window.Handle) : !DesktopThumbnail.CanUseLiveSource(window.Handle)))
        {
            return null;
        }

        Rect rect;
        if (minimized)
        {
            if (!OverlayWindow.TryGetRestoreBounds(window.Handle, out var restore)) return null;
            rect = new Rect { Left = restore.X, Top = restore.Y, Right = restore.X + restore.Width, Bottom = restore.Y + restore.Height };
        }
        else if (!User32.GetWindowRect(window.Handle, out rect)) return null;

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0 || (long)width * height > 36_000_000)
        {
            return null;
        }

        var dc = Gdi32.CreateCompatibleDC(0);
        if (dc == 0) return null;
        var bitmap = (nint)0;
        var old = (nint)0;
        try
        {
            var info = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize,
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32,
            };
            bitmap = CreateDIBSection(dc, in info, Gdi32.DibRgbColors, out _, 0, 0);
            if (bitmap == 0) return null;
            old = Gdi32.SelectObject(dc, bitmap);
            if (old == 0 || old == -1 || !PrintWindow(window.Handle, dc, RenderFullContent) ||
                !window.Exists || (hidden && !IsStagedHidden(window.Handle)) ||
                !TryGetDisplayAffinity(window.Handle, out affinity) || affinity != 0)
            {
                return null;
            }

            if (transition)
            {
                var clip = minimized || hidden ? rect : ClipToVisibleBounds(window.Handle, rect);
                bounds = new PixelRect(clip.Left, clip.Top, clip.Right - clip.Left, clip.Bottom - clip.Top);
                var local = bounds with { X = clip.Left - rect.Left, Y = clip.Top - rect.Top };
                var frame = ReadScaledFrame(dc, local, TransitionMaxEdge);
                if (frame is not null) preview = ReadScaledFrame(dc, local, MaxEdge);
                return frame;
            }

            return ReadScaledFrame(dc, new PixelRect(0, 0, width, height), MaxEdge);
        }
        finally
        {
            if (old != 0 && old != -1) _ = Gdi32.SelectObject(dc, old);
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            _ = Gdi32.DeleteDC(dc);
        }
    }

    private static bool IsStagedHidden(nint hwnd) =>
        !User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd) && !User32.IsHungAppWindow(hwnd) &&
        Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out var cloak, sizeof(int)) >= 0 && cloak == 0;
    private static Rect ClipToVisibleBounds(nint hwnd, Rect source)
    {
        if (Dwmapi.DwmGetWindowFrame(hwnd, Dwmapi.DwmwaExtendedFrameBounds, out var visible, Marshal.SizeOf<Rect>()) < 0)
            return source;
        var left = Math.Max(source.Left, visible.Left);
        var top = Math.Max(source.Top, visible.Top);
        var right = Math.Min(source.Right, visible.Right);
        var bottom = Math.Min(source.Bottom, visible.Bottom);
        return right > left && bottom > top
            ? new Rect { Left = left, Top = top, Right = right, Bottom = bottom }
            : source;
    }

    internal static WindowPreviewFrame? ReadScaledFrame(nint source, PixelRect area, int maxEdge)
    {
        const int halftone = 4;
        var (width, height) = GetFrameSize(area.Width, area.Height, maxEdge);
        var dc = Gdi32.CreateCompatibleDC(0);
        if (dc == 0) return null;
        var bitmap = (nint)0;
        var old = (nint)0;
        try
        {
            var info = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize, Width = width, Height = -height, Planes = 1, BitCount = 32,
            };
            bitmap = CreateDIBSection(dc, in info, Gdi32.DibRgbColors, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return null;
            old = Gdi32.SelectObject(dc, bitmap);
            if (old == 0 || old == -1) return null;
            _ = Gdi32.SetStretchBltMode(dc, halftone);
            _ = Gdi32.SetBrushOrgEx(dc, 0, 0, 0);
            if (!Gdi32.StretchBlt(dc, 0, 0, width, height, source, area.X, area.Y,
                area.Width, area.Height, Gdi32.SrcCopy)) return null;

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
            return HasImage(pixels) ? new WindowPreviewFrame(width, height, pixels) : null;
        }
        finally
        {
            if (old != 0 && old != -1) _ = Gdi32.SelectObject(dc, old);
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            _ = Gdi32.DeleteDC(dc);
        }
    }

    internal static (int Width, int Height) GetFrameSize(int width, int height, int maximumEdge = MaxEdge)
    {
        var scale = Math.Min(1.0, maximumEdge / (double)Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal static bool HasImage(ReadOnlySpan<byte> pixels)
    {
        for (var i = 4; i + 2 < pixels.Length; i += 4)
        {
            if (pixels[i] != pixels[0] || pixels[i + 1] != pixels[1] || pixels[i + 2] != pixels[2])
            {
                return true;
            }
        }
        return false;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowDisplayAffinity", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool TryGetDisplayAffinity(nint window, out uint affinity);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(nint window, nint dc, uint flags);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(
        nint dc, in Gdi32.BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
}
