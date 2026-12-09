namespace GlazeShell.Core.Display;

public readonly record struct DesktopMenuObstacle(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
}

public static class DesktopMenuPlacement
{
    public static (double X, double Y, double Width, double Height, double MaximumHeight) Place(
        double screenWidth, double screenHeight, double topInset, DesktopMenuObstacle dock,
        double clickX, double clickY, double desiredWidth, double desiredHeight, double gap = 12)
    {
        if (screenWidth <= 0 || screenHeight <= 0) return default;
        var edgeX = Math.Min(gap, screenWidth / 4);
        var edgeY = Math.Min(gap, screenHeight / 4);
        var width = Math.Clamp(desiredWidth, 1, Math.Max(1, screenWidth - 2 * edgeX));
        var x = Math.Clamp(clickX, edgeX, Math.Max(edgeX, screenWidth - edgeX - width));
        var top = Math.Clamp(topInset + edgeY, edgeY, Math.Max(edgeY, screenHeight - edgeY - 1));
        var bottom = screenHeight - edgeY;
        if (dock.Width > 0 && dock.Height > 0 && x < dock.Right + edgeX && x + width > dock.X - edgeX)
        {
            var leftFits = dock.X - edgeX - width >= edgeX;
            var rightFits = dock.Right + edgeX + width <= screenWidth - edgeX;
            if (dock.Y - edgeY - top < Math.Min(120, desiredHeight) && (leftFits || rightFits))
            {
                var left = dock.X - edgeX - width;
                var right = dock.Right + edgeX;
                x = leftFits && (!rightFits || Math.Abs(clickX - left) <= Math.Abs(clickX - right)) ? left : right;
            }
            else
            {
                bottom = Math.Min(bottom, dock.Y - edgeY);
            }
        }

        var maximumHeight = Math.Max(1, bottom - top);
        var height = Math.Clamp(desiredHeight, 1, maximumHeight);
        var preferredY = clickY + height > bottom && clickY - height >= top ? clickY - height : clickY;
        var y = Math.Clamp(preferredY, top, Math.Max(top, bottom - height));
        return (x, y, width, height, maximumHeight);
    }
}
