using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed class CalendarDisclosureViewport : Panel
{
    private readonly RectangleGeometry _clip = new();
    private double _progress;

    public CalendarDisclosureViewport() => Clip = _clip;

    internal double Progress
    {
        get => _progress;
        set
        {
            if (_progress == value) return;
            _progress = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;
        var child = Children[0];
        child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(child.DesiredSize.Width, child.DesiredSize.Height * _progress);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _clip.Rect = new Rect(0, 0, finalSize.Width, finalSize.Height);
        if (Children.Count != 0)
        {
            var child = Children[0];
            child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
        }
        return finalSize;
    }
}
