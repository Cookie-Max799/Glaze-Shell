namespace GlazeShell.Core.Switching;

public static class OverviewRevealGeometry
{
    public static (int Left, int Top, int Right, int Bottom) GetCutout(
        int width, int height, int x, int y, double progress)
    {
        x = Math.Clamp(x, 0, width);
        y = Math.Clamp(y, 0, height);
        progress = Math.Clamp(progress, 0, 1);
        return (x - (int)Math.Round(x * progress), y - (int)Math.Round(y * progress),
            x + (int)Math.Round((width - x) * progress), y + (int)Math.Round((height - y) * progress));
    }
}
