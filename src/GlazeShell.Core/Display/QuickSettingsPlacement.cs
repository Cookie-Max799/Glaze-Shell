namespace GlazeShell.Core.Display;

/// <summary>Logical bounds for the Control Center below the status pill, outside the lower-priority popup flow.</summary>
public readonly record struct QuickSettingsPlacement(double Top, double Right, double Width, double MaxHeight)
{
    public const double PreferredWidth = 380;
    public const double ScreenInset = 12;
    public const double AnchorGap = 6;

    public static QuickSettingsPlacement Resolve(double viewportWidth, double viewportHeight, double barHeight, double? anchorRight)
    {
        viewportWidth = Math.Max(1, viewportWidth);
        var inset = Math.Min(ScreenInset, (viewportWidth - 1) / 2);
        var width = Math.Min(PreferredWidth, viewportWidth - (2 * inset));
        var right = Math.Clamp(anchorRight is { } anchor ? viewportWidth - anchor : inset,
            inset, Math.Max(inset, viewportWidth - inset - width));
        var top = barHeight + AnchorGap;

        return new(top, right, width, Math.Max(1, viewportHeight - top - ScreenInset));
    }
}
