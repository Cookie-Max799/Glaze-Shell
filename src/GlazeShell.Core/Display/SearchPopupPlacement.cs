namespace GlazeShell.Core.Display;

public readonly record struct SearchPopupPlacement(double Top, double Width, double Height)
{
    public const double PreferredWidth = 440;

    public static SearchPopupPlacement Resolve(double viewportWidth, double viewportHeight, double barHeight,
        double gap, int resultCount)
    {
        const double inset = 12;
        const double rowHeight = 46;
        viewportWidth = Math.Max(1, viewportWidth);
        var width = Math.Min(PreferredWidth, Math.Max(1, viewportWidth - 2 * inset));
        var top = barHeight + gap;
        var availableHeight = Math.Max(1, viewportHeight - top - inset);
        var height = Math.Min(availableHeight, Math.Max(56, Math.Min(336, Math.Max(0, resultCount) * rowHeight) + 14));
        return new(top, width, height);
    }
}
