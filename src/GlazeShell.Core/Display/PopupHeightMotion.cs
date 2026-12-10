namespace GlazeShell.Core.Display;

public static class PopupHeightMotion
{
    public const double DurationMilliseconds = 235;

    public static double Fit(double contentHeight, double availableHeight) =>
        Math.Clamp(double.IsFinite(contentHeight) ? contentHeight : 1, 1,
            double.IsFinite(availableHeight) ? Math.Max(1, availableHeight) : 1);

    public static double Interpolate(double from, double to, double elapsedMilliseconds)
    {
        var t = Math.Clamp(elapsedMilliseconds / DurationMilliseconds, 0, 1);
        var eased = t * t * (3 - 2 * t);
        return from + ((to - from) * eased);
    }
}
