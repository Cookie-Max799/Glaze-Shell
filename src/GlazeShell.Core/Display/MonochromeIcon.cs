namespace GlazeShell.Core.Display;

public static class MonochromeIcon
{
    /// <summary>Recolors premultiplied BGRA without flattening the icon's alpha or shading.</summary>
    public static byte[] KeepRelief(ReadOnlySpan<byte> pixels, byte red, byte green, byte blue)
    {
        if (pixels.Length % 4 != 0)
            throw new ArgumentException("Expected premultiplied BGRA pixels.", nameof(pixels));

        var result = pixels.ToArray();
        var lightInk = (54 * red + 183 * green + 19 * blue) >= 128 * 256;
        for (var i = 0; i < result.Length; i += 4)
        {
            var alpha = result[i + 3];
            if (alpha == 0) continue;
            var luminance = Math.Min(255, (54 * result[i + 2] + 183 * result[i + 1] + 19 * result[i]) / alpha);
            var strength = lightInk ? 158 + luminance * 97 / 255 : 255 - luminance * 76 / 255;
            var end = lightInk ? 0 : 255;
            result[i] = Shade(blue, end, strength, alpha);
            result[i + 1] = Shade(green, end, strength, alpha);
            result[i + 2] = Shade(red, end, strength, alpha);
        }
        return result;

        static byte Shade(int ink, int end, int strength, int alpha) =>
            (byte)(((ink * strength + end * (255 - strength)) * alpha + 32512) / 65025);
    }

    public static byte[] Tint(ReadOnlySpan<byte> bgra, byte red, byte green, byte blue)
    {
        if (bgra.Length % 4 != 0) throw new ArgumentException("Expected BGRA.", nameof(bgra));
        var keepDetail = HasDetail(bgra);
        var result = new byte[bgra.Length];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            result[i] = blue;
            result[i + 1] = green;
            result[i + 2] = red;
            result[i + 3] = TintAlpha(bgra, i, keepDetail);
        }
        return result;
    }

    private static bool HasDetail(ReadOnlySpan<byte> bgra)
    {
        var shadow = 0;
        var highlight = 0;
        var opaque = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 192) continue;
            opaque++;
            var light = Luminance(bgra[i], bgra[i + 1], bgra[i + 2]);
            if (light < 145) shadow++;
            if (light > 200) highlight++;
        }
        return shadow > opaque / 10 && highlight > opaque / 20;
    }

    private static byte TintAlpha(ReadOnlySpan<byte> bgra, int i, bool keepDetail) =>
        keepDetail
            ? (byte)Math.Round(bgra[i + 3] * Math.Clamp((220 - Luminance(bgra[i], bgra[i + 1], bgra[i + 2])) / 65.0, 0, 1))
            : bgra[i + 3];

    public static (int Width, int Height, byte[] Pixels) Compact(ReadOnlySpan<byte> bgra, int width, int height,
        int edge, byte red, byte green, byte blue)
    {
        if (width is < 1 or > 1024 || height is < 1 or > 1024 || bgra.Length != width * height * 4)
            throw new ArgumentException("Expected a complete BGRA image.", nameof(bgra));
        ArgumentOutOfRangeException.ThrowIfLessThan(edge, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(edge, 128);
        var scale = edge / (double)Math.Max(width, height);
        var targetWidth = Math.Max(1, (int)Math.Round(width * scale));
        var targetHeight = Math.Max(1, (int)Math.Round(height * scale));
        var backing = FindBacking(bgra, width, height);
        var keepDetail = backing < 0 && HasDetail(bgra);
        var alpha = new byte[bgra.Length / 4];
        for (var i = 0; i < alpha.Length; i++)
        {
            var source = i * 4;
            alpha[i] = backing < 0
                ? TintAlpha(bgra, source, keepDetail)
                : (byte)Math.Round(bgra[source + 3] * Math.Clamp((ColorDistance(bgra, source, backing) - 24) / 70.0, 0, 1));
        }

        var output = new byte[targetWidth * targetHeight * 4];
        var stepX = width / (double)targetWidth;
        var stepY = height / (double)targetHeight;
        for (var y = 0; y < targetHeight; y++)
        for (var x = 0; x < targetWidth; x++)
        {
            var left = x * stepX;
            var top = y * stepY;
            var right = Math.Min(width, (x + 1) * stepX);
            var bottom = Math.Min(height, (y + 1) * stepY);
            var sum = 0.0;
            for (var sy = (int)top; sy < (int)Math.Ceiling(bottom); sy++)
            for (var sx = (int)left; sx < (int)Math.Ceiling(right); sx++)
            {
                var overlapX = Math.Min(right, sx + 1) - Math.Max(left, sx);
                var overlapY = Math.Min(bottom, sy + 1) - Math.Max(top, sy);
                sum += alpha[sy * width + sx] * overlapX * overlapY;
            }
            var opacity = (byte)Math.Clamp(Math.Round(sum / (stepX * stepY)), 0, 255);
            var offset = (y * targetWidth + x) * 4;
            output[offset] = (byte)((blue * opacity + 127) / 255);
            output[offset + 1] = (byte)((green * opacity + 127) / 255);
            output[offset + 2] = (byte)((red * opacity + 127) / 255);
            output[offset + 3] = opacity;
        }
        return (targetWidth, targetHeight, output);
    }

    private static int FindBacking(ReadOnlySpan<byte> bgra, int width, int height)
    {
        if (width < 8 || height < 8) return -1;
        Span<int> samples = stackalloc int[12];
        for (var n = 0; n < 3; n++)
        {
            var x = (n + 1) * (width - 1) / 4;
            var y = (n + 1) * (height - 1) / 4;
            samples[n] = ((height / 7) * width + x) * 4;
            samples[n + 3] = (((height - 1) - height / 7) * width + x) * 4;
            samples[n + 6] = (y * width + width / 7) * 4;
            samples[n + 9] = (y * width + width - 1 - width / 7) * 4;
        }
        var best = -1;
        var bestVotes = 0;
        foreach (var sample in samples)
        {
            if (bgra[sample + 3] < 192) continue;
            var votes = 0;
            foreach (var other in samples)
                if (bgra[other + 3] >= 192 && ColorDistance(bgra, sample, other) < 70) votes++;
            if (votes > bestVotes) { bestVotes = votes; best = sample; }
        }
        if (bestVotes < 8) return -1;

        var flattened = 0;
        var clearArt = 0;
        var opaque = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            if (bgra[i + 3] < 192) continue;
            opaque++;
            var distance = ColorDistance(bgra, i, best);
            if (distance < 70) flattened++;
            if (distance >= 95) clearArt++;
        }
        return flattened >= opaque * .5 && clearArt >= opaque * .09 ? best : -1;
    }

    private static int ColorDistance(ReadOnlySpan<byte> bgra, int first, int second) =>
        Math.Abs(bgra[first] - bgra[second]) + Math.Abs(bgra[first + 1] - bgra[second + 1]) +
        Math.Abs(bgra[first + 2] - bgra[second + 2]);

    private static int Luminance(byte blue, byte green, byte red) => (54 * red + 183 * green + 19 * blue) >> 8;
}
