namespace GlazeShell.Core.Theming;

public static class TooltipContrast
{
    public static (GlazeTheme Theme, byte Opacity) Resolve(
        GlazeTheme baseTheme, string? baseColorId, string? accentId, GlassBackdrop? backdrop, byte requestedOpacity)
    {
        var local = GlazePalette.ResolveInsetTheme(baseTheme, baseColorId, accentId,
            backdrop?.Average.RelativeLuminance);
        var inset = local with { Glass = GlazePalette.InsetSurface(local) };
        return backdrop is { } pixels
            ? pixels.Resolve(inset, requestedOpacity)
            : GlazePalette.ResolveReadingSurface(inset, byte.MaxValue, null, compactPopup: true);
    }
}
