namespace GlazeShell.Core.Display;

public sealed class PointerClickRelease
{
    private bool _wasDown;
    private (int X, int Y, long Time)? _press;

    public bool Observe(bool down, bool eligible, int x, int y, int tolerance, long time)
    {
        var changed = down != _wasDown;
        _wasDown = down;
        if (changed && down)
        {
            _press = eligible ? (x, y, time) : null;
            return false;
        }

        if (_press is not { } press) return false;
        if (!eligible || time - press.Time is < 0 or > 1000 ||
            Math.Abs((long)x - press.X) > tolerance || Math.Abs((long)y - press.Y) > tolerance)
        {
            _press = null;
            return false;
        }
        if (down) return false;
        _press = null;
        return changed;
    }
}
