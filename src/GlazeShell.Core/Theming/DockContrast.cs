namespace GlazeShell.Core.Theming;

public static class DockContrast
{
    public static byte ShelfEdgeOpacity(byte dockGlassOpacity, bool highContrast) =>
        highContrast ? byte.MaxValue : Math.Min(dockGlassOpacity, (byte)36);

    public static bool UseLightColors(double luminance, bool? previous) =>
        luminance >= (previous is null ? 0.30 : previous.Value ? 0.25 : 0.35);

    public static (GlazeColor Tint, GlazeColor TipFill, GlazeColor TipText, GlazeColor Separator, GlazeColor Focus) Resolve(GlazeTheme theme)
    {
        var fill = GlazePalette.InsetSurface(theme);
        var reference = theme.IsLight ? new GlazeColor(186, 186, 186) : new GlazeColor(85, 85, 85);
        var focus = theme.AccentForeground.EnsureContrastAgainst([reference, fill], 3, towardWhite: !theme.IsLight);
        var separator = GlazeColor.Mix(fill, focus, 0.65);
        return (theme.Glass, fill, theme.TextPrimary, separator, focus);
    }
}
