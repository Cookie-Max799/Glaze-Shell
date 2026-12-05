namespace GlazeShell.Core.Switching;

public sealed class PanelEdgeReveal
{
    private bool _armed;

    public static int ZonePixels(double scale) => Math.Max(1, (int)Math.Ceiling(5 * scale));

    public static bool ContainsHorizontalEdge(int x, int y, int left, int width, int edgeY, bool bottom, int zonePixels) =>
        width > 0 && x >= left && x < left + width &&
        (bottom ? y >= edgeY - zonePixels && y < edgeY : y >= edgeY && y < edgeY + zonePixels);

    public void Reset(bool? pointerAtEdge) => _armed = pointerAtEdge == false;

    public bool Observe(bool? pointerAtEdge)
    {
        if (pointerAtEdge == false) _armed = true;
        return pointerAtEdge == true && _armed;
    }
}
