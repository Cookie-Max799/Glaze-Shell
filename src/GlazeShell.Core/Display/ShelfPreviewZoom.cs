using System.Drawing;

namespace GlazeShell.Core.Display;

public readonly record struct ShelfPreviewZoom(double Scale, double OffsetX, double OffsetY)
{
    public static ShelfPreviewZoom Fit => new(1, 0, 0);

    public static double WheelFactor(int wheelDelta) =>
        Math.Pow(1.25, Math.Clamp(wheelDelta / 120d, -6, 6));

    public ShelfPreviewZoom ZoomBy(double magnification, double focusX, double focusY)
    {
        if (!double.IsFinite(magnification) || magnification <= 0 ||
            !double.IsFinite(focusX) || !double.IsFinite(focusY)) return this;
        var next = Math.Clamp(Scale * magnification, 1, 4);
        if (next == 1) return Fit;
        if (next == Scale) return this;
        var factor = next / Scale;
        return new(next, OffsetX * factor + (Math.Clamp(focusX, 0, 1) - 0.5) * (1 - factor),
            OffsetY * factor + (Math.Clamp(focusY, 0, 1) - 0.5) * (1 - factor));
    }

    public ShelfPreviewZoom Pan(double dx, double dy) =>
        Scale <= 1 ? Fit : this with { OffsetX = Math.Clamp(OffsetX + dx, -2, 2), OffsetY = Math.Clamp(OffsetY + dy, -2, 2) };

    public ShelfPreviewZoom Clamp(double fittedWidth, double fittedHeight, double width, double height)
    {
        var limitX = width > 0 ? Math.Max(0, (fittedWidth * Scale - width) / (2 * width)) : 0;
        var limitY = height > 0 ? Math.Max(0, (fittedHeight * Scale - height) / (2 * height)) : 0;
        return this with { OffsetX = Math.Clamp(OffsetX, -limitX, limitX), OffsetY = Math.Clamp(OffsetY, -limitY, limitY) };
    }

    public Rectangle Apply(Rectangle fit, Rectangle viewport)
    {
        if (Scale <= 1 || fit.IsEmpty || viewport.IsEmpty) return fit;
        var limited = Clamp(fit.Width, fit.Height, viewport.Width, viewport.Height);
        var width = (int)Math.Round(fit.Width * Scale);
        var height = (int)Math.Round(fit.Height * Scale);
        return new Rectangle(
            fit.X + (fit.Width - width) / 2 + (int)Math.Round(limited.OffsetX * viewport.Width),
            fit.Y + (fit.Height - height) / 2 + (int)Math.Round(limited.OffsetY * viewport.Height),
            width, height);
    }
}
