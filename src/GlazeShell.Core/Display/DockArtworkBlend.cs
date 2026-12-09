using System.Drawing;

namespace GlazeShell.Core.Display;

public static class DockArtworkBlend
{
    public static bool Render(Span<byte> destination, int stride, RectangleF artwork, Rectangle viewport,
        Rectangle glass, int glassRadius, ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, double opacity,
        bool paintInsideGlass = false, Span<int> owners = default, int owner = 0,
        DockArtworkMipMap.Level coarse = default, double coarseWeight = 0)
    {
        if (stride <= 0 || sourceWidth <= 0 || sourceHeight <= 0 || artwork.Width <= 0 || artwork.Height <= 0)
            return false;
        var outputHeight = destination.Length / (stride * 4);
        var coverage = Rectangle.FromLTRB((int)Math.Floor(artwork.Left), (int)Math.Floor(artwork.Top),
            (int)Math.Ceiling(artwork.Right), (int)Math.Ceiling(artwork.Bottom));
        var visible = Rectangle.Intersect(Rectangle.Intersect(coverage, viewport), new Rectangle(0, 0, stride, outputHeight));
        if (visible.Width <= 0 || visible.Height <= 0) return false;

        Span<HorizontalSample> columns = visible.Width <= 256 ? stackalloc HorizontalSample[visible.Width] : [];
        for (var offset = 0; offset < columns.Length; offset++)
        {
            columns[offset] = SampleColumn(artwork, sourceWidth, visible.Left + offset);
        }

        var filter = coarseWeight > 0 && coarse.Pixels is not null && coarse.Width > 0 && coarse.Height > 0;
        Span<HorizontalSample> coarseColumns = filter && visible.Width <= 256
            ? stackalloc HorizontalSample[visible.Width] : [];
        for (var offset = 0; offset < coarseColumns.Length; offset++)
        {
            coarseColumns[offset] = SampleColumn(artwork, coarse.Width, visible.Left + offset);
        }
        var painted = false;
        var trackOwners = !owners.IsEmpty && owners.Length >= outputHeight * stride;

        for (var y = visible.Top; y < visible.Bottom; y++)
        {
            var v = Math.Clamp((y - artwork.Top + 0.5) * sourceHeight / artwork.Height - 0.5, 0, sourceHeight - 1);
            var y0 = (int)v;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var northRow = y0 * sourceWidth * 4;
            var southRow = y1 * sourceWidth * 4;
            var coverageY = Math.Min(y + 1, artwork.Bottom) - Math.Max(y, artwork.Top);
            var fractionY = v - y0;
            var cv = filter ? Math.Clamp((y - artwork.Top + 0.5) * coarse.Height / artwork.Height - 0.5, 0, coarse.Height - 1) : 0;
            var cy = (int)cv;
            var cNorth = cy * coarse.Width * 4;
            var cSouth = Math.Min(cy + 1, coarse.Height - 1) * coarse.Width * 4;
            for (var x = visible.Left; x < visible.Right; x++)
            {
                if (!paintInsideGlass && DockSilhouette.ContainsGlass(glass, glassRadius, x, y)) continue;
                var column = columns.IsEmpty ? SampleColumn(artwork, sourceWidth, x) : columns[x - visible.Left];
                var pixelOpacity = opacity * column.Coverage * coverageY;
                var nw = northRow + column.Left;
                var ne = northRow + column.Right;
                var sw = southRow + column.Left;
                var se = southRow + column.Right;
                var c = filter ? (coarseColumns.IsEmpty ? SampleColumn(artwork, coarse.Width, x) :
                    coarseColumns[x - visible.Left]) : default;
                var alpha = FilterChannel(source, coarse.Pixels, 3, nw, ne, sw, se, column.Fraction, fractionY,
                    c, cNorth, cSouth, cv - cy, filter ? coarseWeight : 0, pixelOpacity);
                if (alpha == 0) continue;

                var pixel = y * stride + x;
                if (trackOwners) owners[pixel] = owner;
                var index = pixel * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    var color = channel == 3 ? alpha :
                        FilterChannel(source, coarse.Pixels, channel, nw, ne, sw, se, column.Fraction, fractionY,
                        c, cNorth, cSouth, cv - cy, filter ? coarseWeight : 0, pixelOpacity);
                    destination[index + channel] = (byte)Math.Min(255, color +
                        (destination[index + channel] * (255 - alpha) + 127) / 255);
                }
                painted = true;
            }
        }
        return painted;
    }

    private readonly record struct HorizontalSample(int Left, int Right, double Fraction, float Coverage);

    private static HorizontalSample SampleColumn(RectangleF artwork, int sourceWidth, int x)
    {
        var u = Math.Clamp((x - artwork.Left + 0.5) * sourceWidth / artwork.Width - 0.5, 0, sourceWidth - 1);
        var x0 = (int)u;
        return new HorizontalSample(x0 * 4, Math.Min(x0 + 1, sourceWidth - 1) * 4, u - x0,
            Math.Min(x + 1, artwork.Right) - Math.Max(x, artwork.Left));
    }

    private static int FilterChannel(ReadOnlySpan<byte> fine, ReadOnlySpan<byte> coarse, int channel,
        int nw, int ne, int sw, int se, double u, double v, HorizontalSample c, int cNorth, int cSouth,
        double cv, double weight, double opacity)
    {
        var color = Interpolate(fine, nw, ne, sw, se, channel, u, v);
        if (weight > 0)
        {
            var prefiltered = Interpolate(coarse, cNorth + c.Left, cNorth + c.Right,
                cSouth + c.Left, cSouth + c.Right, channel, c.Fraction, cv);
            color += (prefiltered - color) * weight;
        }
        return (int)Math.Round(color * opacity);
    }

    private static double Interpolate(ReadOnlySpan<byte> source, int nw, int ne, int sw, int se,
        int channel, double u, double v)
    {
        var north = source[nw + channel] * (1 - u) + source[ne + channel] * u;
        var south = source[sw + channel] * (1 - u) + source[se + channel] * u;
        return north * (1 - v) + south * v;
    }
}