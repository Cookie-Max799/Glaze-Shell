namespace GlazeShell.Core.Display;

public sealed class DockArtworkMipMap
{
    private readonly Level[] _levels;

    public DockArtworkMipMap(int width, int height, byte[] premultipliedPixels)
    {
        if (width <= 0 || height <= 0 || premultipliedPixels.Length != checked(width * height * 4))
            throw new ArgumentException("Expected a complete premultiplied BGRA image.", nameof(premultipliedPixels));

        Width = width;
        Height = height;
        var source = new Level(width, height, premultipliedPixels);
        var levels = new List<Level> { source };
        while (Math.Min(source.Width, source.Height) >= 16)
        {
            source = Reduce(source);
            levels.Add(source);
        }
        _levels = levels.ToArray();
    }

    public int Width { get; }
    public int Height { get; }

    public Level SelectLevel(double targetWidth, double targetHeight)
    {
        return _levels[FindLevel(targetWidth, targetHeight)];
    }

    /// <summary>Continuously prefilter a moving icon instead of switching raster on an exact size boundary.</summary>
    public Filter SelectFilter(double targetWidth, double targetHeight)
    {
        var index = FindLevel(targetWidth, targetHeight);
        var fine = _levels[index];
        if (index + 1 == _levels.Length || targetWidth <= 0 || targetHeight <= 0)
            return new Filter(fine, fine, 0);

        var coarse = _levels[index + 1];
        var scale = Math.Min(fine.Width / targetWidth, fine.Height / targetHeight);
        var step = Math.Min(fine.Width / (double)coarse.Width, fine.Height / (double)coarse.Height);
        var weight = Math.Clamp(Math.Log2(scale) / Math.Log2(step), 0, 1);
        return new Filter(fine, coarse, weight);
    }

    private int FindLevel(double targetWidth, double targetHeight)
    {
        var index = 0;
        while (index + 1 < _levels.Length &&
            _levels[index + 1].Width >= targetWidth && _levels[index + 1].Height >= targetHeight)
            index++;
        return index;
    }

    public readonly record struct Filter(Level Fine, Level Coarse, double CoarseWeight);
    private static Level Reduce(Level source)
    {
        var width = (source.Width + 1) / 2;
        var height = (source.Height + 1) / 2;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var top = y * 2;
            var bottom = Math.Min(top + 1, source.Height - 1);
            for (var x = 0; x < width; x++)
            {
                var left = x * 2;
                var right = Math.Min(left + 1, source.Width - 1);
                var a = (top * source.Width + left) * 4;
                var b = (top * source.Width + right) * 4;
                var c = (bottom * source.Width + left) * 4;
                var d = (bottom * source.Width + right) * 4;
                var offset = (y * width + x) * 4;
                for (var channel = 0; channel < 4; channel++)
                {
                    pixels[offset + channel] = (byte)((source.Pixels[a + channel] + source.Pixels[b + channel] +
                        source.Pixels[c + channel] + source.Pixels[d + channel] + 2) / 4);
                }
            }
        }
        return new Level(width, height, pixels);
    }

    public readonly record struct Level(int Width, int Height, byte[] Pixels);
}
