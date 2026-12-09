using System.Runtime.InteropServices;
using GlazeShell.Core.Theming;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

/// <summary>A DPI-scaled, premultiplied native label that is not constrained by its owner's client area.</summary>
public sealed record NativePillCaption(int Width, int Height, byte[] Pixels)
{
    public static NativePillCaption? Create(string label, double dpiScale, GlazeColor fill, GlazeColor ink)
    {
        if (string.IsNullOrEmpty(label) || label.Length > 90) return null;
        var scale = Math.Clamp(dpiScale, .75, 4);
        var dc = Gdi32.CreateCompatibleDC(0);
        if (dc == 0) return null;
        nint font = 0, oldFont = 0, bitmap = 0, oldBitmap = 0;
        try
        {
            font = CreateFontW(-(int)Math.Round(13 * scale), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
            if (font == 0 || (oldFont = Gdi32.SelectObject(dc, font)) is 0 or -1) return null;
            var measured = new Rect();
            const uint single = 0x20, noPrefix = 0x800;
            if (DrawTextW(dc, label, label.Length, ref measured, single | noPrefix | 0x400) <= 0) return null;
            var width = measured.Right + (int)Math.Ceiling(24 * scale);
            var height = measured.Bottom + (int)Math.Ceiling(12 * scale);
            if (width <= 0 || width > 2048 || height <= 0 || height > 192) return null;

            var info = new Gdi32.BitmapInfoHeader
            {
                Size = Gdi32.BitmapInfoHeaderSize, Width = width, Height = -height, Planes = 1, BitCount = 32,
            };
            bitmap = CreateDIBSection(dc, in info, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0 || (oldBitmap = Gdi32.SelectObject(dc, bitmap)) is 0 or -1) return null;
            var pixels = new byte[width * height * 4];
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            _ = SetBkMode(dc, 1);
            _ = SetTextColor(dc, 0xFFFFFF);
            var rect = new Rect { Right = width, Bottom = height };
            _ = DrawTextW(dc, label, label.Length, ref rect, single | noPrefix | 0x1 | 0x4);
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            var radius = Math.Min(height / 2d, 10 * scale);
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var ax = Math.Max(0, Math.Max(radius - (x + .5), (x + .5) - (width - radius)));
                var ay = Math.Max(0, Math.Max(radius - (y + .5), (y + .5) - (height - radius)));
                var coverage = Math.Clamp(radius + .5 - Math.Sqrt(ax * ax + ay * ay), 0, 1);
                var index = (y * width + x) * 4;
                var text = pixels[index + 1] / 255d;
                pixels[index] = Mix(fill.B, ink.B, text, coverage);
                pixels[index + 1] = Mix(fill.G, ink.G, text, coverage);
                pixels[index + 2] = Mix(fill.R, ink.R, text, coverage);
                pixels[index + 3] = (byte)Math.Round(255 * coverage);
            }
            return new NativePillCaption(width, height, pixels);
        }
        finally
        {
            if (oldBitmap is not (0 or -1)) _ = Gdi32.SelectObject(dc, oldBitmap);
            if (oldFont is not (0 or -1)) _ = Gdi32.SelectObject(dc, oldFont);
            if (bitmap != 0) _ = Gdi32.DeleteObject(bitmap);
            if (font != 0) _ = Gdi32.DeleteObject(font);
            _ = Gdi32.DeleteDC(dc);
        }
    }

    private static byte Mix(byte fill, byte ink, double text, double coverage) =>
        (byte)Math.Round((fill + (ink - fill) * text) * coverage);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateFontW(int height, int width, int escapement, int orientation, int weight,
        uint italic, uint underline, uint strikeout, uint charSet, uint outputPrecision,
        uint clipPrecision, uint quality, uint pitchAndFamily, string face);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateDIBSection(nint dc, in Gdi32.BitmapInfoHeader header, uint usage,
        out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int SetBkMode(nint dc, int mode);
    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern uint SetTextColor(nint dc, uint color);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DrawTextW(nint dc, string text, int length, ref Rect rect, uint format);
}