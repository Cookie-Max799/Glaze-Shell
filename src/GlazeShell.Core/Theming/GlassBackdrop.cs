namespace GlazeShell.Core.Theming;

public readonly record struct GlassBackdrop(GlazeColor Average, GlazeColor Dark, GlazeColor Bright)
{
    public static GlassBackdrop FromBgra(ReadOnlySpan<byte> pixels)
    {
        if (pixels.IsEmpty || pixels.Length % 4 != 0) throw new ArgumentException("Expected complete BGRA pixels.", nameof(pixels));
        var samples = new (double Light, GlazeColor Color)[pixels.Length / 4];
        long r = 0, g = 0, b = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var offset = i * 4;
            var color = new GlazeColor(pixels[offset + 2], pixels[offset + 1], pixels[offset]);
            samples[i] = (color.RelativeLuminance, color);
            r += color.R;
            g += color.G;
            b += color.B;
        }

        Array.Sort(samples, static (a, b) => a.Light.CompareTo(b.Light));
        var count = samples.Length;
        var trim = count / 50;
        return new(new((byte)(r / count), (byte)(g / count), (byte)(b / count)),
            samples[trim].Color, samples[count - trim - 1].Color);
    }

    public bool SimilarTo(GlassBackdrop other) =>
        Math.Abs(Average.R - other.Average.R) < 12 && Math.Abs(Average.G - other.Average.G) < 12 &&
        Math.Abs(Average.B - other.Average.B) < 12 &&
        Math.Abs(Dark.RelativeLuminance - other.Dark.RelativeLuminance) < 0.04 &&
        Math.Abs(Bright.RelativeLuminance - other.Bright.RelativeLuminance) < 0.04;

    public GlassBackdrop Under(GlazeColor overlay)
    {
        GlazeColor Composite(GlazeColor color) => GlazeColor.Mix(color, overlay, overlay.A / 255.0);
        return new(Composite(Average), Composite(Dark), Composite(Bright));
    }

    public (GlazeTheme Theme, byte Opacity) Resolve(GlazeTheme theme, byte requestedOpacity)
    {
        var tint = GlazeColor.Mix(theme.Glass, Average, 0.10 * (1 - requestedOpacity / 255.0)).WithAlpha(255);
        var ink = theme.IsLight ? GlazeColor.Black : GlazeColor.White;
        var opacity = requestedOpacity;
        var range = Under(tint.WithAlpha(opacity));
        bool Readable(GlassBackdrop surface) => ink.ContrastRatio(surface.Dark) >= 5 &&
            ink.ContrastRatio(surface.Bright) >= 5 && ink.ContrastRatio(surface.Average) >= 5;
        if (!Readable(range))
        {
            int low = opacity, high = 255;
            while (high - low > 1)
            {
                var middle = (low + high) / 2;
                if (Readable(Under(tint.WithAlpha((byte)middle)))) high = middle;
                else low = middle;
            }
            opacity = (byte)high;
            range = Under(tint.WithAlpha(opacity));
        }

        GlazeColor[] surfaces = [range.Dark, range.Average, range.Bright, theme.Surface, theme.Elevated, tint];
        GlazeColor Adjust(GlazeColor color, double ratio = 4.5) =>
            color.EnsureContrastAgainst(surfaces, ratio, towardWhite: !theme.IsLight);
        return (theme with
        {
            Glass = tint,
            TextPrimary = Adjust(theme.TextPrimary, 7),
            TextSecondary = Adjust(theme.TextSecondary),
            TextMuted = Adjust(theme.TextMuted),
            AccentForeground = Adjust(theme.AccentForeground)
        }, opacity);
    }
}
