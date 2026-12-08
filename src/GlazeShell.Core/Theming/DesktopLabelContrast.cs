namespace GlazeShell.Core.Theming;

public static class DesktopLabelContrast
{
    private const double Minimum = 4.5;

    /// <summary>
    /// Samples the actual text area. One thin light or dark wallpaper detail should
    /// not reverse the ink choice for most letters in the same label.
    /// </summary>
    public static GlazeColor ResolveSamples(ReadOnlySpan<byte> pixels, GlazeColor darkInk, GlazeColor lightInk)
    {
        if (pixels.IsEmpty || pixels.Length % 4 != 0)
            throw new ArgumentException("Expected complete BGRA samples.", nameof(pixels));

        var count = pixels.Length / 4;
        Span<(double Light, GlazeColor Color)> samples = count <= 64
            ? stackalloc (double, GlazeColor)[count] : new (double, GlazeColor)[count];
        for (var index = 0; index < count; index++)
        {
            var offset = index * 4;
            var color = new GlazeColor(pixels[offset + 2], pixels[offset + 1], pixels[offset]);
            samples[index] = (color.RelativeLuminance, color);
        }
        samples.Sort(static (a, b) => a.Light.CompareTo(b.Light));
        var trim = count / 10;
        return Resolve(new(samples[count / 2].Color, samples[trim].Color, samples[count - trim - 1].Color),
            darkInk, lightInk);
    }

    public static GlazeColor Resolve(GlassBackdrop backdrop, GlazeColor darkInk, GlazeColor lightInk)
    {
        double Score(GlazeColor ink) => Math.Min(ink.ContrastRatio(backdrop.Average),
            Math.Min(ink.ContrastRatio(backdrop.Dark), ink.ContrastRatio(backdrop.Bright)));

        var darkScore = Score(darkInk);
        var lightScore = Score(lightInk);
        if (Math.Max(darkScore, lightScore) >= Minimum)
            return darkScore >= lightScore ? darkInk : lightInk;

        var black = Score(GlazeColor.Black);
        var white = Score(GlazeColor.White);
        if (Math.Abs(black - white) > .001) return black > white ? GlazeColor.Black : GlazeColor.White;
        return GlazeColor.OnAccent(backdrop.Average);
    }
}
