using System.Drawing;

namespace GlazeShell.Core.Switching;

/// <summary>Projects real screen geometry into a miniature desktop without stretching its aspect ratio.</summary>
public static class TaskViewGeometry
{
    public const double TopBarHeight = 30;
    public const double TrayOverlap = 4;
    public const double PreviewGapFromBar = 8;
    public const double TrayPadding = 10;
    public const double TrayTop = TopBarHeight - TrayOverlap;
    public const double PreviewTop = TopBarHeight + PreviewGapFromBar;

    public static double AttachedTrayWidth(double viewportWidth, double cardWidth, int count, double gap, double inset)
    {
        if (count <= 0) return 0;
        var cards = count * cardWidth + (count - 1) * gap;
        return Math.Min(Math.Max(0, viewportWidth - 2 * inset), cards + 2 * TrayPadding);
    }

    public static RectangleF Fit(Rectangle monitor, RectangleF canvas)
    {
        if (monitor.Width <= 0 || monitor.Height <= 0 || canvas.Width <= 0 || canvas.Height <= 0)
            return RectangleF.Empty;

        var scale = Math.Min(canvas.Width / monitor.Width, canvas.Height / monitor.Height);
        var width = monitor.Width * scale;
        var height = monitor.Height * scale;
        return new RectangleF(canvas.X + (canvas.Width - width) / 2,
            canvas.Y + (canvas.Height - height) / 2, width, height);
    }

    public static RectangleF Project(Rectangle monitor, Rectangle window, RectangleF desktop)
    {
        var intersection = Rectangle.Intersect(monitor, window);
        if (intersection.Width <= 0 || intersection.Height <= 0 || desktop.Width <= 0 || desktop.Height <= 0)
            return RectangleF.Empty;

        return new RectangleF(desktop.X + (window.X - monitor.X) * desktop.Width / monitor.Width,
            desktop.Y + (window.Y - monitor.Y) * desktop.Height / monitor.Height,
            window.Width * desktop.Width / monitor.Width,
            window.Height * desktop.Height / monitor.Height);
    }
}
