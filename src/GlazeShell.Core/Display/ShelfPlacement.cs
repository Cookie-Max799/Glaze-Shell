using System.Drawing;

namespace GlazeShell.Core.Display;

public static class ShelfPlacement
{
    public static Point Resolve(Point target, Size size, Rectangle work, Rectangle visibleBar, int gap)
    {
        if (work.Width <= 0 || work.Height <= 0 || size.Width <= 0 || size.Height <= 0) return target;

        var right = Math.Max(work.Left, work.Right - size.Width);
        var bottom = Math.Max(work.Top, work.Bottom - size.Height);
        var x = Math.Clamp(target.X, work.Left, right);
        var y = Math.Clamp(target.Y, work.Top, bottom);
        var candidate = new Rectangle(x, y, size.Width, size.Height);
        if (visibleBar.Height > 0 && visibleBar.Width > 0 && candidate.IntersectsWith(visibleBar))
        {
            // Keep the grab handle below the revealed bar even if the body needs to scroll.
            var lastVisibleHandle = Math.Max(work.Top, work.Bottom - Math.Min(30, size.Height));
            y = Math.Clamp(Math.Max(y, visibleBar.Bottom + Math.Max(0, gap)), work.Top, lastVisibleHandle);
        }
        return new Point(x, y);
    }
}
