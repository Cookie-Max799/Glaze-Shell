using System.Drawing;

namespace GlazeShell.Core.Display;

/// <summary>Geometry shared by the dock's glass mask and pointer hit testing, in physical pixels.</summary>
public static class DockSilhouette
{
    public const double GlassInsetDips = 13;
    public const int TilePaddingTopDips = 25;
    public const double TileHoverLiftDips = 10;
    public const double TileHoverScale = 1.65;

    public static double ArtworkTopReserveDips(double tileDips) =>
        Math.Max(10, Math.Ceiling(TileHoverLiftDips + (TileHoverScale - 1) * tileDips - TilePaddingTopDips + 4));

    public static Rectangle OcclusionFootprint(Rectangle dock, int artworkTopReserve) =>
        dock.Width > 0 && dock.Height > 0
            ? Rectangle.FromLTRB(dock.Left, dock.Top - Math.Max(0, artworkTopReserve), dock.Right, dock.Bottom)
            : Rectangle.Empty;

    public static bool HoldsHover(Rectangle dock, int extraX, int extraTop, int x, int y) =>
        x >= dock.Left - extraX && x < dock.Right + extraX &&
        y >= dock.Top - extraTop && y < dock.Bottom;

    public static bool ContainsGlass(Rectangle glass, int radius, int x, int y)
    {
        if (!glass.Contains(x, y)) return false;

        radius = Math.Clamp(radius, 0, Math.Min(glass.Width, glass.Height) / 2);
        if (y >= glass.Top + radius || x >= glass.Left + radius && x < glass.Right - radius)
            return true;

        var centerX = x < glass.Left + radius ? glass.Left + radius : glass.Right - radius;
        var dx = x + 0.5 - centerX;
        var dy = y + 0.5 - glass.Top - radius;
        return dx * dx + dy * dy <= radius * radius;
    }

    public static void CollectArtworkOverflow(
        List<Rectangle> destination, Rectangle artwork, Rectangle glass, Rectangle viewport,
        int glassRadius, ReadOnlySpan<byte> pixels, int width, int height, int artworkRadius = 0)
    {
        var visible = VisibleOverflow(artwork, glass, viewport, glassRadius);
        if (visible.IsEmpty) return;

        var hasPixels = width > 0 && height > 0 && pixels.Length == width * height * 4;
        artworkRadius = Math.Clamp(artworkRadius, 0, Math.Min(artwork.Width, artwork.Height) / 2);
        for (var y = visible.Top; y < Math.Min(visible.Bottom, glass.Top + glassRadius); y++)
        {
            var start = -1;
            var sy = hasPixels ? Math.Min(height - 1, (int)((y - artwork.Top + 0.5) * height / artwork.Height)) : 0;
            for (var x = visible.Left; x <= visible.Right; x++)
            {
                var painted = x < visible.Right && !ContainsGlass(glass, glassRadius, x, y);
                if (painted && hasPixels)
                {
                    var sx = Math.Min(width - 1, (int)((x - artwork.Left + 0.5) * width / artwork.Width));
                    painted = pixels[(sy * width + sx) * 4 + 3] >= 128;
                }
                else if (painted && artworkRadius > 0)
                {
                    var centerX = Math.Clamp(x + 0.5, artwork.Left + artworkRadius, artwork.Right - artworkRadius);
                    var centerY = Math.Clamp(y + 0.5, artwork.Top + artworkRadius, artwork.Bottom - artworkRadius);
                    var dx = x + 0.5 - centerX;
                    var dy = y + 0.5 - centerY;
                    painted = dx * dx + dy * dy <= artworkRadius * artworkRadius;
                }

                if (painted && start < 0) start = x;
                if (!painted && start >= 0)
                {
                    destination.Add(new Rectangle(start, y, x - start, 1));
                    start = -1;
                }
            }
        }
    }

    public static Rectangle VisibleOverflow(Rectangle tile, Rectangle glass, Rectangle viewport, int glassRadius)
    {
        var visible = Rectangle.Intersect(tile, viewport);
        if (visible.Width <= 0 || visible.Height <= 0) return Rectangle.Empty;

        // A tile can also occupy a small part of a top rounded corner at the far ends of the dock.
        var radius = Math.Clamp(glassRadius, 0, Math.Min(glass.Width, glass.Height) / 2);
        var fullyInside = ContainsGlass(glass, radius, visible.Left, visible.Top) &&
            ContainsGlass(glass, radius, visible.Right - 1, visible.Top);

        return fullyInside ? Rectangle.Empty : visible;
    }
}
