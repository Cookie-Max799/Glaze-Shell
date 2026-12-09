using System.Drawing;

namespace GlazeShell.Core.Display;

public static class RecycleGenieMotion
{
    public const int DurationMs = WindowGenieMotion.DurationMs;

    // The drop artwork and window snapshots use the same premultiplied BGRA format.
    // Share the deformation so tweaks cannot make recycling and minimizing drift apart.
    public static bool Render(Span<byte> pixels, int width, int height, RectangleF origin, PointF mouth,
        ReadOnlySpan<byte> icon, int iconWidth, int iconHeight, double progress) =>
        WindowGenieMotion.Render(pixels, width, height, origin, mouth, icon, iconWidth, iconHeight, progress);
}
