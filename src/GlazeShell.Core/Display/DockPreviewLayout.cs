namespace GlazeShell.Core.Display;

public readonly record struct DockPreviewCard(double X, double Y, double Width, double Height, double SlotX, double SlotWidth);

/// <summary>Fits each source independently, then shrinks the row uniformly only to meet its screen budget.</summary>
public static class DockPreviewLayout
{
    private const double MaxWidth = 210;
    private const double MaxHeight = 128;
    private const double MinimumSlotWidth = 58;
    private const double DefaultAspect = 16.0 / 10;
    public const double Gap = 8;

    public static DockPreviewCard[] Create(IReadOnlyList<double> aspects, double widthBudget, double heightBudget)
    {
        ArgumentNullException.ThrowIfNull(aspects);
        if (aspects.Count == 0 || !double.IsFinite(widthBudget) || !double.IsFinite(heightBudget) ||
            heightBudget <= 0 || widthBudget <= Gap * (aspects.Count - 1)) return [];

        var maxHeight = Math.Min(MaxHeight, heightBudget);
        var sizes = new DockPreviewCard[aspects.Count];
        var available = widthBudget - Gap * (aspects.Count - 1);
        var minimum = Math.Min(MinimumSlotWidth, available / sizes.Length);
        for (var index = 0; index < aspects.Count; index++)
        {
            var ratio = aspects[index];
            if (!double.IsFinite(ratio) || ratio <= 0) ratio = DefaultAspect;
            var height = Math.Min(maxHeight, MaxWidth / ratio);
            var width = Math.Min(MaxWidth, maxHeight * ratio);
            sizes[index] = new(0, 0, width, height, 0, 0);
        }

        // Reserve readable hit-width before scaling, without stretching any source.
        var scale = 1d;
        if (sizes.Sum(card => Math.Max(minimum, card.Width)) > available)
        {
            var low = 0d;
            var high = 1d;
            for (var step = 0; step < 32; step++)
            {
                var probe = (low + high) / 2;
                if (sizes.Sum(card => Math.Max(minimum, card.Width * probe)) <= available)
                    low = probe;
                else
                    high = probe;
            }
            scale = low;
        }
        var rowHeight = sizes.Max(card => card.Height) * scale;
        var x = 0d;
        for (var index = 0; index < sizes.Length; index++)
        {
            var size = sizes[index];
            var width = size.Width * scale;
            var height = size.Height * scale;
            var slotWidth = Math.Max(minimum, width);
            sizes[index] = new(x + (slotWidth - width) / 2, (rowHeight - height) / 2, width, height, x, slotWidth);
            x += slotWidth + Gap;
        }

        return sizes;
    }
}
