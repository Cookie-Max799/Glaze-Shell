namespace GlazeShell.Core.Display;

public readonly record struct ShelfPreviewFrame(double Scale, double Width, double Height)
{
    public static ShelfPreviewFrame Fit(double sourceWidth, double sourceHeight, double width, double height)
    {
        if (!Usable(sourceWidth) || !Usable(sourceHeight) || !Usable(width) || !Usable(height)) return default;
        var scale = Math.Min(width / sourceWidth, height / sourceHeight);
        return new(scale, sourceWidth * scale, sourceHeight * scale);
    }

    private static bool Usable(double extent) => double.IsFinite(extent) && extent > 0;
}
