namespace GlazeShell.Core.Display;

/// <summary>A premultiplied matte silhouette for window transitions without a snapshot.</summary>
public static class DockColdLaunchArtwork
{
    public static byte[] Create(int width, int height, byte red, byte green, byte blue)
    {
        if (width is < 1 or > 192 || height is < 1 or > 192) return [];
        var pixels = new byte[width * height * 4];
        var radius = Math.Min(width, height) * .19;
        var feather = Math.Max(1, Math.Min(width, height) * .035);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var dx = Math.Abs(x + .5 - width / 2d) - (width / 2d - radius);
            var dy = Math.Abs(y + .5 - height / 2d) - (height / 2d - radius);
            var distance = Math.Sqrt(Math.Max(dx, 0) * Math.Max(dx, 0) +
                Math.Max(dy, 0) * Math.Max(dy, 0)) + Math.Min(Math.Max(dx, dy), 0) - radius;
            var coverage = Math.Clamp(-distance / feather, 0, 1);
            if (coverage == 0) continue;

            var alpha = (int)Math.Round(105 * coverage);
            var offset = (y * width + x) * 4;
            pixels[offset] = (byte)((blue * alpha + 127) / 255);
            pixels[offset + 1] = (byte)((green * alpha + 127) / 255);
            pixels[offset + 2] = (byte)((red * alpha + 127) / 255);
            pixels[offset + 3] = (byte)alpha;
        }

        return pixels;
    }
}
