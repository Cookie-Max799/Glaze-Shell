namespace GlazeShell.Core.Switching;

/// <summary>Logical-unit target expansion for intentional Alt+Tab window drags.</summary>
public static class OverviewDropTargeting
{
    public const double ReachBelowCard = 52;
    public const int ArmMilliseconds = 130;

    public static bool IsBelowCard(double x, double y, double left, double right, double bottom) =>
        x >= left && x < right && y >= bottom && y - bottom <= ReachBelowCard;

    public static int SideDirection(double x, double screenWidth, double deltaX, double deltaY)
    {
        if (x < 0 || x >= screenWidth) return 0;
        var width = Math.Min(46, screenWidth / 4);
        var side = x < width ? -1 : x >= screenWidth - width ? 1 : 0;
        return side != 0 && side * deltaX >= 24 && Math.Abs(deltaX) >= Math.Abs(deltaY) * 0.6
            ? side : 0;
    }

    public static bool CanCommitForgivingTarget(bool sameHint, double hoverMilliseconds) =>
        sameHint && hoverMilliseconds >= ArmMilliseconds;
}
