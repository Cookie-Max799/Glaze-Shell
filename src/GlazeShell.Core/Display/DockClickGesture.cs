namespace GlazeShell.Core.Display;

public enum DockPointerButton
{
    Primary,
    Context,
}

public sealed class DockClickGesture<T> where T : class
{
    private Pressed? _primary;
    private Pressed? _context;

    public void Press(DockPointerButton button, T? target, int x, int y, long time)
    {
        ref var slot = ref Slot(button);
        slot = target is null ? null : new Pressed(target, x, y, time);
    }

    public T? Release(DockPointerButton button, int x, int y, int tolerance, long time)
    {
        ref var slot = ref Slot(button);
        var press = slot;
        slot = null;
        return press is { } item && time - item.Time is >= 0 and <= 4000 &&
            Math.Abs((long)x - item.X) <= tolerance && Math.Abs((long)y - item.Y) <= tolerance
            ? item.Target : null;
    }

    public void Cancel()
    {
        _primary = null;
        _context = null;
    }

    private ref Pressed? Slot(DockPointerButton button)
    {
        if (button == DockPointerButton.Context) return ref _context;
        return ref _primary;
    }

    private sealed record Pressed(T Target, int X, int Y, long Time);
}
