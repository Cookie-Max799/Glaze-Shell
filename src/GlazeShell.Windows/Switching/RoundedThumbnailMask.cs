using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

/// <summary>Paints the matte outside the antialiased arc over a rectangular live preview.</summary>
public static class RoundedThumbnailMask
{
    private const int Samples = 8;
    private const int MaxCachedRadius = 64;
    private static readonly byte[]?[] CornerAlpha = new byte[MaxCachedRadius + 1][];

    public static void Paint(PixelRect bounds, IReadOnlyList<PixelRect> visible, int radius,
        uint rgb, byte[] premultipliedBgra)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var length = checked(bounds.Width * bounds.Height * 4);
        Array.Clear(premultipliedBgra, 0, length);
        radius = Math.Clamp(radius, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        if (radius == 0 || visible.Count == 0) return;

        var blue = (byte)rgb;
        var green = (byte)(rgb >> 8);
        var red = (byte)(rgb >> 16);
        var alphaMap = radius <= MaxCachedRadius ? GetCornerAlpha(radius) : null;
        var fullyVisible = visible.Count == 1 && visible[0] == bounds;
        for (var y = 0; y < radius; y++)
        for (var x = 0; x < radius; x++)
        {
            var alpha = alphaMap is null ? SampleAlpha(radius, x, y) : alphaMap[y * radius + x];
            if (alpha == 0) continue;
            Write(x, y, alpha);
            Write(bounds.Width - 1 - x, y, alpha);
            Write(x, bounds.Height - 1 - y, alpha);
            Write(bounds.Width - 1 - x, bounds.Height - 1 - y, alpha);
        }

        void Write(int x, int y, byte alpha)
        {
            var px = bounds.X + x;
            var py = bounds.Y + y;
            if (!fullyVisible && !Contains(visible, px, py)) return;
            var index = (y * bounds.Width + x) * 4;
            premultipliedBgra[index] = Premultiply(blue, alpha);
            premultipliedBgra[index + 1] = Premultiply(green, alpha);
            premultipliedBgra[index + 2] = Premultiply(red, alpha);
            premultipliedBgra[index + 3] = alpha;
        }
    }

    private static byte[] GetCornerAlpha(int radius)
    {
        var existing = Volatile.Read(ref CornerAlpha[radius]);
        if (existing is not null) return existing;

        var alpha = new byte[radius * radius];
        for (var y = 0; y < radius; y++)
        for (var x = 0; x < radius; x++)
            alpha[y * radius + x] = SampleAlpha(radius, x, y);
        return Interlocked.CompareExchange(ref CornerAlpha[radius], alpha, null) ?? alpha;
    }

    private static byte SampleAlpha(int radius, int x, int y)
    {
        var outside = 0;
        for (var sy = 0; sy < Samples; sy++)
        for (var sx = 0; sx < Samples; sx++)
        {
            var dx = radius - x - (sx + 0.5) / Samples;
            var dy = radius - y - (sy + 0.5) / Samples;
            if (dx * dx + dy * dy > (double)radius * radius) outside++;
        }

        return (byte)((outside * 255 + Samples * Samples / 2) / (Samples * Samples));
    }

    private static bool Contains(IReadOnlyList<PixelRect> parts, int x, int y)
    {
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (x >= part.X && x < part.X + part.Width && y >= part.Y && y < part.Y + part.Height)
                return true;
        }
        return false;
    }

    private static byte Premultiply(byte channel, byte alpha) => (byte)((channel * alpha + 127) / 255);
}
