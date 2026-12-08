namespace GlazeShell.Core.Switching;

public static class OverviewHeaderReservation
{
    public static double Grow(double reserved, double barHeight, double? obstacleBottom, double gap)
    {
        var required = Math.Max(barHeight, obstacleBottom.GetValueOrDefault() + gap);
        return reserved <= 0 || required > reserved + 2 ? required : reserved;
    }
}
