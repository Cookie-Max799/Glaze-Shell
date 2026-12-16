using GlazeShell.Core.Models;

namespace GlazeShell.Core.Display;

public readonly record struct DockGroupSlot(int X, int Bottom, int Width)
{
    public bool Contains(int x, int y, int visibleHeight) =>
        x >= X && x < X + Width && y >= Bottom - visibleHeight && y < Bottom;
}

public readonly record struct DockGroupPage(int First, int Count, int Page, int Pages, int StartX,
    int Bottom, int Width, int ExtraPixels, int Gap, DockGroupSlot? Pager)
{
    public DockGroupSlot SlotAt(int index) => new(StartX + index * (Width + Gap) + Math.Min(index, ExtraPixels),
        Bottom, Width + (index < ExtraPixels ? 1 : 0));
}

public sealed class DockGroupEdgeReveal
{
    private const int ExitGraceMilliseconds = 420;
    private long _until;
    private long _stripUntil;

    public bool TitleAllowed(long now) => now >= _stripUntil;

    public bool Observe(bool enabled, bool atEdge, bool overRevealedShelf, long now)
    {
        if (!enabled)
        {
            _until = _stripUntil = 0;
            return false;
        }
        if (atEdge && now >= _until) _stripUntil = now + 180;
        if (atEdge || (overRevealedShelf && now < _until)) _until = now + ExitGraceMilliseconds;
        return now < _until;
    }
}

public static class DockGroupVisibility
{
    // Dock/desktop exposure is independent of permission to open over an app.
    public static DockGroupSlot? IdleSlot(DockGroupSlot slot, DockGroupSlot exposed,
        int minimumExposedWidth, bool desktopOrDockVisible) =>
        desktopOrDockVisible ? slot : exposed.Width >= minimumExposedWidth ? exposed : null;

    public static DockGroupSlot OverlaySlot(DockGroupSlot slot, int screenBottom, bool appCoversPhysicalEdge) =>
        appCoversPhysicalEdge ? slot with { Bottom = screenBottom } : slot;
}

public static class DockGroupLayout
{
    public static DockGroupSlot? Fit(MonitorBounds screen, MonitorBounds work, int dockLeft,
        int dockWidth, double scale, DockGroupSide side) =>
        Pack(screen, work, dockLeft, dockWidth, scale, side, 1, 0)?.SlotAt(0);

    public static DockGroupPage? Pack(MonitorBounds screen, MonitorBounds work, int dockLeft,
        int dockWidth, double scale, DockGroupSide side, int count, int requestedPage)
    {
        if (dockWidth <= 0 || count <= 0 || !double.IsFinite(scale) || scale <= 0) return null;
        int Px(double dips) => Math.Max(1, (int)Math.Ceiling(dips * scale));
        var left = Math.Max(screen.X, work.X) + Px(12);
        var right = Math.Min(screen.X + screen.Width, work.X + work.Width) - Px(12);
        var onLeft = side == DockGroupSide.Left;
        var start = onLeft ? left : Math.Max(left, dockLeft + dockWidth);
        var end = onLeft ? Math.Min(right, dockLeft) : right;
        var room = end - start;
        var gap = Px(6);
        var minimum = Px(96);
        var crampedMinimum = Px(56);
        if (room < crampedMinimum) return null;

        // A normal page sizes labels for the available width. Only reserve a paging
        // control when not all the cards can fit without making their labels unreadable.
        var capacity = Math.Max(1, (room + gap) / (minimum + gap));
        var pagerWidth = 0;
        if (count > capacity)
        {
            pagerWidth = Math.Clamp(room - crampedMinimum - gap, 0, Px(52));
            if (pagerWidth < Px(25)) pagerWidth = 0;
            if (pagerWidth != 0) capacity = Math.Max(1, (room - pagerWidth) / (minimum + gap));
        }

        var pages = 1 + (count - 1) / capacity;
        var page = Math.Clamp(requestedPage, 0, pages - 1);
        var first = page * capacity;
        var visible = Math.Min(capacity, count - first);
        var tilesRoom = room - (pagerWidth == 0 ? 0 : pagerWidth + gap);
        var distributable = tilesRoom - (visible - 1) * gap;
        var width = distributable / visible;
        var extra = distributable % visible;
        var x = onLeft && pagerWidth != 0 ? start + pagerWidth + gap : start;
        var bottom = Math.Min(screen.Y + screen.Height, work.Y + work.Height);
        var pager = pagerWidth == 0 ? (DockGroupSlot?)null :
            new DockGroupSlot(onLeft ? start : end - pagerWidth, bottom, pagerWidth);
        return new DockGroupPage(first, visible, page, pages, x, bottom, width, extra, gap, pager);
    }
}
