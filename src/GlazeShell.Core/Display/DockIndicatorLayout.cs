namespace GlazeShell.Core.Display;

public readonly record struct DockIndicatorLayout(int Segments, double SegmentWidth, double Gap, int NumericCount)
{
    public static DockIndicatorLayout Resolve(int windows, double tileWidth)
    {
        if (windows <= 0 || !double.IsFinite(tileWidth) || tileWidth <= 0) return default;

        var width = Math.Max(0, tileWidth - 5);
        if (windows == 1) return new(1, Math.Min(12, width), 0, 0);

        const double gap = 1.75;
        var availablePerSegment = (width - (windows - 1) * gap) / windows;
        return availablePerSegment >= 1.75
            ? new(windows, Math.Min(7, availablePerSegment), gap, 0)
            : new(0, 0, 0, windows);
    }
}
