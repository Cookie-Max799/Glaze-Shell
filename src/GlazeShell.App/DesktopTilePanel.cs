using GlazeShell.Core.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed class DesktopTilePanel : Panel
{
    private DesktopGridPreferences _preferences = new();
    private Size _viewport;
    private Rect _exclusion;
    private double _verticalOffset;
    internal Action<Presentation.DesktopIconViewModel>? LoadIcon { get; set; }
    internal Action<Presentation.DesktopIconViewModel, Rect>? UpdateLabel { get; set; }
    internal DesktopGridGeometry? Geometry { get; private set; }
    internal IReadOnlyDictionary<string, DesktopGridPoint> Positions { get; private set; } =
        new Dictionary<string, DesktopGridPoint>(StringComparer.Ordinal);

    internal void Configure(DesktopGridPreferences preferences, Size viewport, Rect exclusion)
    {
        if (ReferenceEquals(_preferences, preferences) && _viewport == viewport && _exclusion == exclusion)
        {
            return;
        }
        _preferences = preferences;
        _viewport = viewport;
        _exclusion = exclusion;
        InvalidateMeasure();
    }

    internal static string Key(Presentation.DesktopIconViewModel icon) =>
        icon.IsDesktopFile ? "file:" + icon.Id : $"app:{icon.TabId}:{icon.Id}";

    internal void UpdateViewport(double verticalOffset)
    {
        _verticalOffset = verticalOffset;
        LoadVisibleIcons();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = _viewport.Width > 0 ? _viewport.Width : double.IsFinite(availableSize.Width) ? availableSize.Width : 126;
        var height = _viewport.Height > 0 ? _viewport.Height : 122;
        var geometry = new DesktopGridGeometry(width, height, Children.Count, _preferences.IconSize, _preferences.Spacing,
            _exclusion.X, _exclusion.Y, _exclusion.Width, _exclusion.Height);
        Geometry = geometry;
        var order = Children.OfType<GridViewItem>().Select(container => container.Content)
            .OfType<Presentation.DesktopIconViewModel>().Select(Key).ToArray();
        var preferred = _preferences.Placements.ToDictionary(p => p.Key,
            p => geometry.ImportPlacement(p, _preferences.Snap, height, _preferences.IconSize, _preferences.Spacing),
            StringComparer.Ordinal);
        Positions = geometry.Arrange(order, preferred, _preferences.AutoArrange, _preferences.Snap);

        foreach (var child in Children)
        {
            child.Measure(new Size(geometry.TileWidth, geometry.TileHeight));
        }
        return new Size(geometry.Width, geometry.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Geometry is not { } geometry)
        {
            return finalSize;
        }
        foreach (var child in Children)
        {
            if (child is FrameworkElement { } element &&
                (element as GridViewItem)?.Content is Presentation.DesktopIconViewModel icon &&
                Positions.TryGetValue(Key(icon), out var point))
            {
                child.Arrange(new Rect(point.X, point.Y, geometry.TileWidth, geometry.TileHeight));
            }
        }
        LoadVisibleIcons();
        return finalSize;
    }

    internal void LoadVisibleIcons()
    {
        if (LoadIcon is not { } load || Geometry is not { } geometry) return;
        var firstY = _verticalOffset - geometry.StepY;
        var lastY = _verticalOffset + _viewport.Height + geometry.StepY;
        foreach (var child in Children)
        {
            if (child is GridViewItem { Content: Presentation.DesktopIconViewModel icon } tile &&
                Positions.TryGetValue(Key(icon), out var position) &&
                position.Y >= firstY && position.Y <= lastY)
            {
                icon.IconSlotSize = _preferences.IconSize + 10;
                if (UpdateLabel is { } update && FindLabel(tile) is { ActualWidth: > 0, ActualHeight: > 0 } label)
                {
                    var rect = label.TransformToVisual(this)
                        .TransformBounds(new Rect(0, 0, label.ActualWidth, label.ActualHeight));
                    update(icon, new Rect(rect.X, rect.Y - _verticalOffset, rect.Width, rect.Height));
                }
                load(icon);
            }
        }
    }
    private static TextBlock? FindLabel(DependencyObject root)
    {
        if (root is TextBlock { Name: "DesktopIconLabel" } label) return label;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindLabel(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        }
        return null;
    }
}
