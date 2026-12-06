using System.Drawing;

namespace GlazeShell.Core.Display;

public static class DockArtworkBlend
{
    public static bool Render(Span<byte> destination, int stride, RectangleF artwork, Rectangle viewport,
        Rectangle glass, int glassRadius, ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, double opacity,
        bool paintInsideGlass = false, Span<int> owners = default, int owner = 0)
    {
        if (stride <= 0 || sourceWidth <= 0 || sourceHeight <= 0 || artwork.Width <= 0 || artwork.Height <= 0)
            return false;
        var outputHeight = destination.Length / (stride * 4);
        var coverage = Rectangle.FromLTRB((int)Math.Floor(artwork.Left), (int)Math.Floor(artwork.Top),
            (int)Math.Ceiling(artwork.Right), (int)Math.Ceiling(artwork.Bottom));
        var visible = Rectangle.Intersect(Rectangle.Intersect(coverage, viewport), new Rectangle(0, 0, stride, outputHeight));
        var painted = false;
        var trackOwners = !owners.IsEmpty && owners.Length >= outputHeight * stride;

        for (var y = visible.Top; y < visible.Bottom; y++)
        {
            var v = Math.Clamp((y - artwork.Top + 0.5) * sourceHeight / artwork.Height - 0.5, 0, sourceHeight - 1);
            var y0 = (int)v;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            for (var x = visible.Left; x < visible.Right; x++)
            {
                if (!paintInsideGlass && DockSilhouette.ContainsGlass(glass, glassRadius, x, y)) continue;
                var coverageX = Math.Min(x + 1, artwork.Right) - Math.Max(x, artwork.Left);
                var coverageY = Math.Min(y + 1, artwork.Bottom) - Math.Max(y, artwork.Top);
                var pixelOpacity = opacity * coverageX * coverageY;
                var u = Math.Clamp((x - artwork.Left + 0.5) * sourceWidth / artwork.Width - 0.5, 0, sourceWidth - 1);
                var x0 = (int)u;
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var nw = (y0 * sourceWidth + x0) * 4;
                var ne = (y0 * sourceWidth + x1) * 4;
                var sw = (y1 * sourceWidth + x0) * 4;
                var se = (y1 * sourceWidth + x1) * 4;
                var alpha = Interpolate(source, nw, ne, sw, se, 3, u - x0, v - y0, pixelOpacity);
                if (alpha == 0) continue;

                var pixel = y * stride + x;
                if (trackOwners) owners[pixel] = owner;
                var index = pixel * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var color = channel == 3 ? alpha :
                        Interpolate(source, nw, ne, sw, se, channel, u - x0, v - y0, pixelOpacity);
                    destination[index + channel] = (byte)Math.Min(255, color +
                        (destination[index + channel] * (255 - alpha) + 127) / 255);
                }
                painted = true;
            }
        }
        return painted;
    }

    private static int Interpolate(ReadOnlySpan<byte> source, int nw, int ne, int sw, int se,
        int channel, double u, double v, double opacity)
    {
        var north = source[nw + channel] * (1 - u) + source[ne + channel] * u;
        var south = source[sw + channel] * (1 - u) + source[se + channel] * u;
        return (int)Math.Round((north * (1 - v) + south * v) * opacity);
    }
}
