namespace GlazeShell.Core.Display;

public readonly record struct ShelfPreviewSize(int Width, int Height)
{
    public static ShelfPreviewSize Default => new(370, 212);

    private const double WebAspect = 16d / 9;

    public static double WebHeight(double viewportWidth) => Math.Max(1, viewportWidth) / WebAspect;

    public static ShelfPreviewSize FitWebCorner(int width, int height, int startWidth, int startHeight,
        int frameInset, int availableWidth, int availableHeight)
    {
        var horizontal = (double)width - startWidth;
        var vertical = (double)height - startHeight;
        var slope = 1 / WebAspect;
        var delta = (horizontal + vertical * slope) / (1 + slope * slope);
        var maxByHeight = (int)Math.Floor(Math.Max(1, availableHeight) * WebAspect) + frameInset;
        var maxWidth = Math.Clamp(Math.Min(availableWidth, maxByHeight), 1, 880);
        var fitWidth = Math.Clamp((int)Math.Round(startWidth + delta), Math.Min(240, maxWidth), maxWidth);
        return new(fitWidth, (int)Math.Round(WebHeight(fitWidth - frameInset)));
    }

    public static ShelfPreviewSize Clamp(int width, int height, int availableWidth, int availableHeight)
    {
        static int Fit(int size, int minimum, int maximum, int available)
        {
            var limit = Math.Clamp(available, 1, maximum);
            return Math.Clamp(size, Math.Min(minimum, limit), limit);
        }

        return new(Fit(width, 240, 880, availableWidth), Fit(height, 128, 610, availableHeight));
    }
}
