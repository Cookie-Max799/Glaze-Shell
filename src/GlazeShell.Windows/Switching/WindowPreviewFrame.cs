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

    public bool IsCaptureExcluded =>
        WindowPreviewFrame.TryGetDisplayAffinity(Handle, out var affinity) && affinity != 0;
}

public sealed record WindowPreviewFrame(int Width, int Height, byte[] Bgra)
{
    private const int MaxEdge = 560;
    private const uint RenderFullContent = 2;

    public static WindowPreviewFrame? Capture(PreviewWindowIdentity window)
    {
        if (!window.Exists || !TryGetDisplayAffinity(window.Handle, out var affinity) || affinity != 0 ||
            !DesktopThumbnail.CanUseLiveSource(window.Handle) ||
            !User32.GetWindowRect(window.Handle, out var rect))
        {
            return null;
        }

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
            bitmap = CreateDIBSection(dc, in info, Gdi32.DibRgbColors, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) return null;
            old = Gdi32.SelectObject(dc, bitmap);
            if (old == 0 || old == -1 || !PrintWindow(window.Handle, dc, RenderFullContent) ||
                !window.Exists || !TryGetDisplayAffinity(window.Handle, out affinity) || affinity != 0)
            {
                return null;
            }

            var (scaledWidth, scaledHeight) = GetFrameSize(width, height);
            var pixels = new byte[scaledWidth * scaledHeight * 4];
            var row = new byte[width * 4];
            for (var y = 0; y < scaledHeight; y++)
            {
                Marshal.Copy(bits + ((y * height / scaledHeight) * row.Length), row, 0, row.Length);
                for (var x = 0; x < scaledWidth; x++)
                {
                    var from = x * width / scaledWidth * 4;
                    var to = (y * scaledWidth + x) * 4;
                    pixels[to] = row[from];
                    pixels[to + 1] = row[from + 1];
                    pixels[to + 2] = row[from + 2];
                    pixels[to + 3] = 255;
                }
            }

            return HasImage(pixels) ? new WindowPreviewFrame(scaledWidth, scaledHeight, pixels) : null;
        }
        finally
        {
            if (old != 0 && old != -1) _ = Gdi32.SelectObject(dc, old);
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            _ = Gdi32.DeleteDC(dc);
        }
    }

    internal static (int Width, int Height) GetFrameSize(int width, int height)
    {
        var scale = Math.Min(1.0, MaxEdge / (double)Math.Max(width, height));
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
