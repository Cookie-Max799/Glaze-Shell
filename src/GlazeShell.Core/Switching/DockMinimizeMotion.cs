namespace GlazeShell.Core.Switching;

public static class DockMinimizeMotion
{
    public const int DurationMilliseconds = 280;
    public const double LatestStartProgress = .23;

    public static (int X, int Y, int Width, int Height) BoundsAt(
        int x, int y, int width, int height, double anchorX, double anchorY, double progress)
    {
        var travel = Ease(progress);
        var scale = 1 - travel;
        var centerX = anchorX + (x + width / 2.0 - anchorX) * scale;
        var centerY = anchorY + (y + height / 2.0 - anchorY) * scale;
        var frameWidth = Math.Max(1, (int)Math.Round(width * scale));
        var frameHeight = Math.Max(1, (int)Math.Round(height * scale));
        return ((int)Math.Round(centerX - frameWidth / 2.0), (int)Math.Round(centerY - frameHeight / 2.0),
            frameWidth, frameHeight);
    }

    public static double OpacityAt(double progress) => 1 - Ease((progress - .55) / .45);

    private static double Ease(double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        return Math.Clamp(t * t * t * (t * (6 * t - 15) + 10), 0, 1);
    }
}
