using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

/// <summary>Paints the matte outside the antialiased arc over a rectangular live preview.</summary>
public static class RoundedThumbnailMask
{
    private const int Samples = 4;

    public static void Paint(PixelRect bounds, IReadOnlyList<PixelRect> visible, int radius,
        uint rgb, byte[] premultipliedBgra)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var length = checked(bounds.Width * bounds.Height * 4);
        Array.Clear(premultipliedBgra, 0, length);
        radius = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var blue = (byte)rgb;
        var green = (byte)(rgb >> 8);
        var red = (byte)(rgb >> 16);
        for (var y = 0; y < radius; y++)
        for (var x = 0; x < radius; x++)
        {
            var outside = 0;
            for (var sy = 0; sy < Samples; sy++)
            for (var sx = 0; sx < Samples; sx++)
            {
                var dx = radius - x - (sx + 0.5) / Samples;
                var dy = radius - y - (sy + 0.5) / Samples;
                if (dx * dx + dy * dy > radius * radius) outside++;
            }
            if (outside == 0) continue;

            var alpha = (byte)((outside * 255 + Samples * Samples / 2) / (Samples * Samples));
            Write(x, y, alpha);
            Write(bounds.Width - 1 - x, y, alpha);
            Write(x, bounds.Height - 1 - y, alpha);
            Write(bounds.Width - 1 - x, bounds.Height - 1 - y, alpha);
        }

        void Write(int x, int y, byte alpha)
        {
            var px = bounds.X + x;
            var py = bounds.Y + y;
            if (!visible.Any(part => px >= part.X && px < part.X + part.Width &&
                py >= part.Y && py < part.Y + part.Height)) return;
            var index = (y * bounds.Width + x) * 4;
            premultipliedBgra[index] = Premultiply(blue, alpha);
            premultipliedBgra[index + 1] = Premultiply(green, alpha);
            premultipliedBgra[index + 2] = Premultiply(red, alpha);
            premultipliedBgra[index + 3] = alpha;
        }
    }

    private static byte Premultiply(byte channel, byte alpha) => (byte)((channel * alpha + 127) / 255);
}
