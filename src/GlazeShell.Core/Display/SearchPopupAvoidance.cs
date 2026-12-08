namespace GlazeShell.Core.Display;

public static class SearchPopupAvoidance
{
    public static (double X, double Y) Resolve(double x, double y, double width, double height,
        SearchPopupPlacement search, double screenWidth, double screenHeight, double gap)
    {
        var searchLeft = (screenWidth - search.Width) / 2;
        var searchRight = searchLeft + search.Width;
        var searchBottom = search.Top + search.Height;
        if (x + width <= searchLeft || x >= searchRight || y + height <= search.Top || y >= searchBottom)
            return (x, y);

        var rightInset = Math.Clamp(screenWidth - x - width, 0, 8);
        var rightLimit = Math.Max(0, screenWidth - width - rightInset);
        var shiftRight = Math.Min(rightLimit, Math.Max(x + gap, searchRight + gap));
        var below = searchBottom + gap;
        if (below + height > screenHeight && shiftRight >= searchRight)
            return (shiftRight, y);
        if (below + height > screenHeight && searchLeft - width - gap >= 0)
            return (searchLeft - width - gap, y);
        return (shiftRight, below);
    }
}
