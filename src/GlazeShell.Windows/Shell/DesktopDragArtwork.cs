using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace GlazeShell.Windows.Shell;

/// <summary>A compact file glyph when the drag source has no usable bitmap icon.</summary>
public static class DesktopDragArtwork
{
    internal const int Width = 36;
    internal const int Height = 40;

    public static SoftwareBitmap CreateFallback()
    {
        using var writer = new DataWriter();
        writer.WriteBytes(CreatePixels());
        return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),
            BitmapPixelFormat.Bgra8, Width, Height, BitmapAlphaMode.Premultiplied);
    }

    internal static byte[] CreatePixels()
    {
        var pixels = new byte[Width * Height * 4];
        for (var y = 2; y < 38; y++)
        for (var x = 5; x < 31; x++)
        {
            // Simplified document with a folded corner and two text strokes.
            if (y < 10 && x > y + 20) continue;

            var ink = x is >= 10 and <= 25 && (y is >= 19 and <= 21 || y is >= 26 and <= 28);
            var fold = x >= 23 && y <= 10;
            var edge = x is 5 or 30 || y is 2 or 37;
            var (blue, green, red) = ink ? ((byte)165, (byte)114, (byte)83) :
                fold || edge ? ((byte)215, (byte)161, (byte)119) : ((byte)254, (byte)239, (byte)215);
            var offset = (y * Width + x) * 4;
            pixels[offset] = blue;
            pixels[offset + 1] = green;
            pixels[offset + 2] = red;
            pixels[offset + 3] = 255;
        }

        return pixels;
    }
}
