using System.Globalization;
using GlazeShell.Core.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace GlazeShell.App;

public sealed class DockWindowIndicators : Grid
{
    public static readonly DependencyProperty WindowCountProperty = DependencyProperty.Register(
        nameof(WindowCount), typeof(int), typeof(DockWindowIndicators), new PropertyMetadata(0, OnChanged));

    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(
        nameof(TileWidth), typeof(double), typeof(DockWindowIndicators), new PropertyMetadata(34d, OnChanged));

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Brush), typeof(DockWindowIndicators), new PropertyMetadata(null, OnChanged));

    public static readonly DependencyProperty BadgeFillProperty = DependencyProperty.Register(
        nameof(BadgeFill), typeof(Brush), typeof(DockWindowIndicators), new PropertyMetadata(null, OnChanged));

    public int WindowCount { get => (int)GetValue(WindowCountProperty); set => SetValue(WindowCountProperty, value); }
    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }
    public Brush? Ink { get => (Brush?)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public Brush? BadgeFill { get => (Brush?)GetValue(BadgeFillProperty); set => SetValue(BadgeFillProperty, value); }

    private readonly StackPanel _segments = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _count = new()
    {
        FontSize = 9,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        TextAlignment = TextAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly Border _badge = new() { CornerRadius = new(4), Padding = new(3, 0, 3, 0) };

    public DockWindowIndicators()
    {
        _badge.Child = _count;
        Children.Add(_segments);
        Children.Add(_badge);
        UpdateVisuals();
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((DockWindowIndicators)sender).UpdateVisuals();

    private void UpdateVisuals()
    {
        var layout = DockIndicatorLayout.Resolve(WindowCount, TileWidth);
        Visibility = WindowCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _badge.Visibility = layout.NumericCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        _segments.Visibility = layout.Segments > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (layout.NumericCount > 0)
        {
            _count.Text = layout.NumericCount.ToString(CultureInfo.CurrentCulture);
            _count.Foreground = Ink;
            _badge.Background = BadgeFill;
            _badge.MaxWidth = Math.Max(1, TileWidth - 3);
        }

        _segments.Spacing = layout.Gap;
        while (_segments.Children.Count > layout.Segments)
            _segments.Children.RemoveAt(_segments.Children.Count - 1);
        while (_segments.Children.Count < layout.Segments)
            _segments.Children.Add(new Border { Height = 3 });

        foreach (var child in _segments.Children.OfType<Border>())
        {
            child.Width = layout.SegmentWidth;
            child.Background = Ink;
            child.CornerRadius = new(Math.Min(1.5, layout.SegmentWidth / 2));
        }
    }
}
