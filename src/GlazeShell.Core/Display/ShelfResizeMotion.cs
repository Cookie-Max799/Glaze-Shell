namespace GlazeShell.Core.Display;

public sealed class ShelfResizeMotion(int width, int height)
{
    private double _width = width;
    private double _height = height;

    public ShelfPreviewSize Advance(ShelfPreviewSize target, double elapsedMs, bool reduceMotion, out bool settled)
    {
        var fraction = reduceMotion ? 1 : 1 - Math.Exp(-Math.Clamp(elapsedMs, 0, 32) / 13d);
        _width = AdvanceAxis(_width, target.Width, fraction);
        _height = AdvanceAxis(_height, target.Height, fraction);
        settled = _width == target.Width && _height == target.Height;
        return new((int)Math.Round(_width), (int)Math.Round(_height));
    }

    private static double AdvanceAxis(double current, int target, double fraction)
    {
        var next = current + (target - current) * fraction;
        return Math.Abs(target - next) <= 0.65 ? target : next;
    }
}
