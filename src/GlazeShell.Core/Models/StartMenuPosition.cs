namespace GlazeShell.Core.Models;

public sealed record StartMenuPosition(string MonitorDeviceName, double Horizontal, double Vertical, int? WidthDips = null, int? HeightDips = null)
{
    public StartMenuPosition AtEdge(StartMenuEdge edge) => edge switch
    {
        StartMenuEdge.Left => this with { Horizontal = 0 },
        StartMenuEdge.Top => this with { Vertical = 0 },
        StartMenuEdge.Bottom => this with { Vertical = 1 },
        _ => this with { Horizontal = 1 },
    };

    public static StartMenuEdge NearestEdge(MonitorBounds bounds, MonitorBounds area, StartMenuEdge preferred)
    {
        var left = Math.Abs(bounds.X - area.X);
        var right = Math.Abs(area.X + area.Width - bounds.X - bounds.Width);
        var top = Math.Abs(bounds.Y - area.Y);
        var bottom = Math.Abs(area.Y + area.Height - bounds.Y - bounds.Height);
        var closest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        var preferredDistance = preferred switch
        {
            StartMenuEdge.Left => left,
            StartMenuEdge.Top => top,
            StartMenuEdge.Bottom => bottom,
            _ => right,
        };
        if (preferredDistance == closest) return preferred;
        if (left == closest) return StartMenuEdge.Left;
        if (right == closest) return StartMenuEdge.Right;
        return top == closest ? StartMenuEdge.Top : StartMenuEdge.Bottom;
    }
}
