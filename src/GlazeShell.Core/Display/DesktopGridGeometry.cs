namespace GlazeShell.Core.Display;

public readonly record struct DesktopGridPoint(double X, double Y);

public sealed record DesktopGridPlacement(string Key, double X, double Y, bool UniformSpacing = false,
    int? GridColumn = null, int? GridRow = null);

public enum DesktopGridSort { Layout, Name, Size, Type, Modified }

public sealed record DesktopGridPreferences
{
    public const int SmallIconSize = 36;

    public int IconSize { get; init; } = 48;
    public int Spacing { get; init; } = 8;
    public bool Snap { get; init; } = true;
    public bool AutoArrange { get; init; } = true;
    public bool ShowIcons { get; init; } = true;
    public DesktopGridSort Sort { get; init; }
    public DesktopGridPlacement[] Placements { get; init; } = [];

    public DesktopGridPreferences Normalize() => this with
    {
        IconSize = Math.Clamp(IconSize, 32, 80),
        Spacing = Math.Clamp(Spacing, 4, 32),
        Sort = Enum.IsDefined(Sort) ? Sort : DesktopGridSort.Layout,
        Placements = (Placements ?? []).Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Key) &&
            p.Key.Length <= 2048 && double.IsFinite(p.X) && double.IsFinite(p.Y))
            .DistinctBy(p => p.Key, StringComparer.Ordinal).Take(2048).ToArray(),
    };
}

public sealed class DesktopGridGeometry
{
    private const double TileContentInset = 4;
    private const double PlacementTolerance = 0.000001;
    private readonly double _exclusionX;
    private readonly double _exclusionY;
    private readonly double _exclusionWidth;
    private readonly double _exclusionHeight;
    private readonly int _bottomVisibleRow;
    private readonly double _oldBottomRowOffset;
    private readonly double _naturalStepX;
    private readonly double _naturalStepY;
    private readonly double _originX;
    private readonly double _originY;
    private readonly double _spanY;

    public DesktopGridGeometry(double width, double height, int count, int iconSize, int spacing,
        double exclusionX = 0, double exclusionY = 0, double exclusionWidth = 0, double exclusionHeight = 0)
    {
        var compact = iconSize <= DesktopGridPreferences.SmallIconSize;
        TileWidth = iconSize + (compact ? 24 : Math.Min(40, 28 + (iconSize - 36) * 0.6));
        TileHeight = iconSize + 42;
        _naturalStepX = TileWidth + spacing;
        _naturalStepY = TileHeight + spacing;
        Width = Math.Max(TileWidth, width);
        Columns = Math.Max(1, (int)Math.Floor((Width + spacing) / _naturalStepX));
        var spanX = Width - TileWidth;
        _originX = Columns == 1 ? spanX / 2 : 0;
        StepX = Columns > 1 ? spanX / (Columns - 1) : _naturalStepX;
        _exclusionX = exclusionX;
        _exclusionY = exclusionY;
        _exclusionWidth = exclusionWidth;
        _exclusionHeight = exclusionHeight;
        var viewportRows = Math.Max(1, (int)Math.Floor((height + spacing) / _naturalStepY));
        _bottomVisibleRow = viewportRows - 1;
        _spanY = Math.Max(0, height - TileHeight);
        _originY = _bottomVisibleRow == 0 ? _spanY / 2 : 0;
        StepY = _bottomVisibleRow > 0 ? _spanY / _bottomVisibleRow : _naturalStepY;
        if (_bottomVisibleRow > 0 && exclusionWidth > 0 && exclusionHeight > 0 &&
            exclusionY + exclusionHeight >= height - PlacementTolerance)
        {
            _oldBottomRowOffset = Math.Max(0, height - TileHeight - _bottomVisibleRow * _naturalStepY);
        }
        Rows = Math.Max(viewportRows, (int)Math.Ceiling(count / (double)Columns));
        var blocked = Enumerable.Range(0, viewportRows * Columns).Count(cell => OverlapsExclusion(At(cell)));
        Rows = Math.Max(Rows, (int)Math.Ceiling((count + blocked) / (double)Columns));
        Height = Math.Max(height, At((Rows - 1) * Columns).Y + TileHeight);
    }

    public double TileWidth { get; }
    public double TileHeight { get; }
    public double StepX { get; }
    public double StepY { get; }
    public double Width { get; }
    public double Height { get; private set; }
    public int Columns { get; }
    public int Rows { get; private set; }

    public DesktopGridPoint Clamp(DesktopGridPoint position) => new(
        Math.Clamp(position.X, 0, Width - TileWidth),
        Math.Clamp(position.Y, 0, Height - TileHeight));

    public DesktopGridPoint At(int cell) => new(
        ColumnX(cell % Columns), RowY(cell / Columns));

    private double ColumnX(double column) =>
        Columns > 1 && column == Columns - 1 ? Width - TileWidth : _originX + column * StepX;

    private double RowY(double row) =>
        _bottomVisibleRow > 0 && row == _bottomVisibleRow ? _spanY : _originY + row * StepY;

    public DesktopGridPlacement SavePlacement(string key, DesktopGridPoint point, bool snap)
    {
        if (!snap) return new(key, point.X, point.Y, UniformSpacing: true);
        var cell = Cell(point);
        return new(key, point.X, point.Y, UniformSpacing: true, GridColumn: cell % Columns, GridRow: cell / Columns);
    }

    public DesktopGridPoint ImportPlacement(DesktopGridPlacement placement, bool snap,
        double viewportHeight, int iconSize, int spacing)
    {
        if (placement is { GridColumn: >= 0 and <= 4096, GridRow: >= 0 and <= 4096 })
            return At(placement.GridRow.Value * Columns + Math.Min(placement.GridColumn.Value, Columns - 1));
        if (!snap) return new DesktopGridPoint(placement.X, placement.Y);

        if (placement.UniformSpacing)
        {
            // Previous layouts moved only the last row. Recover its original cell
            // rather than interpreting its saved pixel coordinate as the new row gap.
            var oldRow = Math.Round(placement.Y / _naturalStepY);
            if (_oldBottomRowOffset > 0 && oldRow >= _bottomVisibleRow)
            {
                var regular = _bottomVisibleRow - 1;
                var bottom = Math.Max(_bottomVisibleRow, Math.Round((placement.Y - _oldBottomRowOffset) / _naturalStepY));
                oldRow = Math.Abs(placement.Y - regular * _naturalStepY) <
                    Math.Abs(placement.Y - bottom * _naturalStepY - _oldBottomRowOffset) ? regular : bottom;
            }
            return new DesktopGridPoint(ColumnX(Math.Round(placement.X / _naturalStepX)), RowY(oldRow));
        }

        var compact = iconSize <= DesktopGridPreferences.SmallIconSize;
        var legacyWidth = iconSize + (compact ? 28 : Math.Min(52, 32 + (iconSize - 32) * 1.25));
        var legacyStepX = legacyWidth + spacing;
        var legacyColumns = Math.Max(1, (int)Math.Floor((Width + spacing) / legacyStepX));
        if (compact && legacyColumns > 1)
            legacyStepX = (Width - legacyWidth) / (legacyColumns - 1);

        var legacyStepY = iconSize + 54 + spacing;
        var lastVisibleRow = Math.Max(0, (int)Math.Floor((viewportHeight + spacing) / legacyStepY) - 1);
        var offset = _exclusionWidth > 0 && _exclusionHeight > 0
            ? Math.Max(0, viewportHeight - ((lastVisibleRow + 1) * legacyStepY - spacing)) : 0;
        var boundary = (lastVisibleRow - 0.5) * legacyStepY + offset / 2;
        var row = placement.Y < boundary
            ? Math.Round(placement.Y / legacyStepY)
            : Math.Round((placement.Y - offset) / legacyStepY);

        return new DesktopGridPoint(ColumnX(Math.Round(placement.X / legacyStepX)), RowY(row));
    }

    public bool OverlapsExclusion(DesktopGridPoint point) =>
        _exclusionWidth > 0 && _exclusionHeight > 0 &&
        point.X < _exclusionX + _exclusionWidth && point.X + TileWidth > _exclusionX &&
        point.Y < _exclusionY + _exclusionHeight && point.Y + TileHeight > _exclusionY;

    public bool CanPlace(DesktopGridPoint point, IEnumerable<DesktopGridPoint> occupied) =>
        !OverlapsExclusion(point) && !occupied.Any(other =>
            Math.Abs(point.X - other.X) < TileWidth - 2 * TileContentInset - PlacementTolerance &&
            Math.Abs(point.Y - other.Y) < TileHeight - 2 * TileContentInset - PlacementTolerance);

    public DesktopGridPoint? FindFreeOffset(
        DesktopGridPoint desired, IReadOnlyList<DesktopGridPoint> moving, IReadOnlyList<DesktopGridPoint> occupied)
    {
        var minX = -moving.Min(point => point.X);
        var maxX = Math.Max(0, Width - TileWidth - moving.Max(point => point.X));
        var minY = -moving.Min(point => point.Y);
        var maxY = Math.Max(0, Height - TileHeight - moving.Max(point => point.Y));
        var target = new DesktopGridPoint(Math.Clamp(desired.X, minX, maxX), Math.Clamp(desired.Y, minY, maxY));
        bool Fits(DesktopGridPoint offset) => moving.All(point =>
            CanPlace(new DesktopGridPoint(point.X + offset.X, point.Y + offset.Y), occupied));

        if (Fits(target)) return target;

        var width = TileWidth - 2 * TileContentInset;
        var height = TileHeight - 2 * TileContentInset;
        DesktopGridPoint? best = null;
        var bestDistance = double.PositiveInfinity;
        void Consider(double x, double y)
        {
            if (x < minX || x > maxX || y < minY || y > maxY) return;
            var distance = Math.Abs(x - target.X) + Math.Abs(y - target.Y);
            var offset = new DesktopGridPoint(x, y);
            if (distance >= bestDistance || !Fits(offset)) return;
            best = offset;
            bestDistance = distance;
        }

        foreach (var point in moving)
        {
            foreach (var other in occupied)
            {
                if (Math.Abs(point.Y + target.Y - other.Y) < height)
                {
                    Consider(other.X - width - point.X, target.Y);
                    Consider(other.X + width - point.X, target.Y);
                }
                if (Math.Abs(point.X + target.X - other.X) < width)
                {
                    Consider(target.X, other.Y - height - point.Y);
                    Consider(target.X, other.Y + height - point.Y);
                }
            }
            if (_exclusionWidth <= 0 || _exclusionHeight <= 0) continue;
            Consider(_exclusionX - TileWidth - point.X, target.Y);
            Consider(_exclusionX + _exclusionWidth - point.X, target.Y);
            Consider(target.X, _exclusionY - TileHeight - point.Y);
            Consider(target.X, _exclusionY + _exclusionHeight - point.Y);
        }
        return best;
    }

    public int Cell(DesktopGridPoint point)
    {
        var row = (int)Math.Clamp(Math.Round((point.Y - _originY) / StepY), 0, Rows - 1);
        var column = (int)Math.Clamp(Math.Round((point.X - _originX) / StepX), 0, Columns - 1);
        return row * Columns + column;
    }

    public Dictionary<string, DesktopGridPoint> Arrange(
        IReadOnlyList<string> order, IReadOnlyDictionary<string, DesktopGridPoint> preferred, bool auto, bool snap)
    {
        var result = new Dictionary<string, DesktopGridPoint>(order.Count, StringComparer.Ordinal);
        var used = new HashSet<int>();
        if (!auto)
        {
            foreach (var key in order)
            {
                if (preferred.TryGetValue(key, out var point))
                {
                    var clamped = Clamp(point);
                    if (snap)
                        result[key] = Reserve(point, used);
                    else if (CanPlace(clamped, result.Values))
                        result[key] = clamped;
                }
            }
        }

        var next = 0;
        foreach (var key in order)
        {
            if (!result.ContainsKey(key))
            {
                while (used.Contains(next) || (snap || auto
                    ? OverlapsExclusion(At(next))
                    : !CanPlace(At(next), result.Values))) next++;
                var point = At(next++);
                result[key] = point;
                Rows = Math.Max(Rows, (next - 1) / Columns + 1);
                Height = Math.Max(Height, point.Y + TileHeight);
            }
        }
        return result;
    }

    public DesktopGridPoint Reserve(DesktopGridPoint position, HashSet<int> used)
    {
        var target = Cell(position);
        if (!OverlapsExclusion(At(target)) && used.Add(target))
        {
            return At(target);
        }

        var best = -1;
        var bestDistance = double.PositiveInfinity;
        for (var candidate = 0; candidate < Columns * Rows; candidate++)
        {
            if (used.Contains(candidate)) continue;
            var point = At(candidate);
            if (OverlapsExclusion(point)) continue;
            var dx = point.X - position.X;
            var dy = point.Y - position.Y;
            var distance = dx * dx + dy * dy;
            if (distance >= bestDistance) continue;
            best = candidate;
            bestDistance = distance;
        }
        if (best >= 0)
        {
            used.Add(best);
            return At(best);
        }

        return At(target);
    }
}
