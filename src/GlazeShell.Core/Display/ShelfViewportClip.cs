namespace GlazeShell.Core.Display;

public readonly record struct ShelfViewportClip(double X, double Y, double Width, double Height, double Radius)
{
    public static ShelfViewportClip Resolve(
        double sourceWidth, double sourceHeight, double viewportWidth, double viewportHeight,
        double scale, double offsetX, double offsetY, double cornerRadius)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0 || scale <= 0)
            return default;

        var left = Math.Clamp(-offsetX / scale, 0, sourceWidth);
        var top = Math.Clamp(-offsetY / scale, 0, sourceHeight);
        var right = Math.Clamp((viewportWidth - offsetX) / scale, left, sourceWidth);
        var bottom = Math.Clamp((viewportHeight - offsetY) / scale, top, sourceHeight);
        var width = right - left;
        var height = bottom - top;
        var radius = Math.Clamp(cornerRadius / scale, 0, Math.Min(width, height) / 2);
        return new(left, top, width, height, radius);
    }
}
