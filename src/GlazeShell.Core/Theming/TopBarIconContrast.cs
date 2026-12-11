namespace GlazeShell.Core.Theming;

public static class TopBarIconContrast
{
    /// <summary>Softens the app glyph ink on glass while protecting small silhouettes.</summary>
    public static GlazeColor Resolve(GlazeColor ink, GlazeColor glass, GlassBackdrop? backdrop)
    {
        var painted = backdrop?.Under(glass) ?? new GlassBackdrop(glass, glass, glass);
        GlazeColor[] surfaces = [painted.Dark, painted.Average, painted.Bright];
        var softened = GlazeColor.Mix(ink, painted.Average, 0.26);
        return softened.EnsureContrastAgainst(surfaces, 4.5,
            towardWhite: ink.RelativeLuminance > painted.Average.RelativeLuminance);
    }
}
