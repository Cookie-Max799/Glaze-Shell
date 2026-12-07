namespace GlazeShell.Core.Theming;

/// <summary>Contrasting accents for opaque overview tiles on unpredictable wallpaper and previews.</summary>
public static class OverviewContrast
{
    public static GlazeColor Outline(GlazeColor candidate, GlazeColor surface) =>
        candidate.WithAlpha(255).EnsureContrastAgainst([surface], 3, towardWhite: surface.RelativeLuminance < 0.179);

    public static GlazeColor PanelCaptionText(GlazeColor surface, GlazeColor foreground) =>
        foreground.WithAlpha(255).EnsureContrastAgainst([surface], 4.5,
            towardWhite: GlazeColor.OnAccent(surface) == GlazeColor.White);

    public static (GlazeColor Fill, GlazeColor Foreground) SelectedCaption(GlazeColor surface, GlazeColor accent)
    {
        var fill = Outline(accent, surface);
        return (fill, GlazeColor.OnAccent(fill));
    }

    public static GlazeColor Separator(GlazeColor surface, GlazeColor foreground) =>
        GlazeColor.Mix(surface.WithAlpha(255), foreground, 0.16);

    public static GlazeColor SelectionMarker(GlazeColor accent, GlazeColor surface, GlazeColor selected) =>
        accent.WithAlpha(255).EnsureContrastAgainst([surface, selected], 3,
            towardWhite: Math.Max(surface.RelativeLuminance, selected.RelativeLuminance) < 0.30);

    public static GlazeColor ButtonState(GlazeColor surface, GlazeColor foreground, GlazeColor accent, double amount)
    {
        // Choose the closest hovered color that preserves AA with the unchanged text/glyph.
        var color = GlazeColor.Mix(surface.WithAlpha(255), accent, amount);
        return color.EnsureContrastAgainst([foreground], 4.5, towardWhite: foreground.RelativeLuminance < 0.179);
    }
}
