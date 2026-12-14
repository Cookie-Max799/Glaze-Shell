namespace GlazeShell.Core.Theming;

public static class TopBarMaterial
{
    // Unlike the compact controls, the full-width backing only supplies tint.
    // Increasing it for text readability made clear and matte converge.
    public static GlazeColor Backing(GlazeTheme theme, int transparency, bool matte, bool hasGlass) =>
        theme.Glass.WithAlpha(hasGlass ? GlazePalette.PanelGlassAlphaFor(transparency, matte) : byte.MaxValue);

    // Avoid flipping over a neutral background while a popover or nearby pixels move.
    public static bool PickLight(bool defaultLight, bool? previous, double? luminance)
    {
        if (luminance is not { } value || !double.IsFinite(value)) return previous ?? defaultLight;
        var threshold = previous switch { true => 0.22, false => 0.37, _ => 0.30 };
        return value >= threshold;
    }
}
