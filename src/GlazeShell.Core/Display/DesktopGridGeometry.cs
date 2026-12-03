namespace GlazeShell.Core.Display;

public readonly record struct DesktopGridPoint(double X, double Y);

public sealed record DesktopGridPlacement(string Key, double X, double Y);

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
    private readonly int _viewportRows;
    private readonly double _bottomRowOffset;

    public DesktopGridGeometry(double width, double height, int count, int iconSize, int spacing,
        double exclusionX = 0, double exclusionY = 0, double exclusionWidth = 0, double exclusionHeight = 0)
    {
        var compact = iconSize <= DesktopGridPreferences.SmallIconSize;
        TileWidth = iconSize + (compact ? 28 : Math.Min(52, 32 + (iconSize - 32) * 1.25));
        TileHeight = iconSize + 54;
        StepY = TileHeight + spacing;
        Width = Math.Max(TileWidth, width);
        var minimumStep = TileWidth + spacing;
        Columns = Math.Max(1, (int)Math.Floor((Width + spacing) / minimumStep));
        StepX = compact && Columns > 1 ? (Width - TileWidth) / (Columns - 1) : minimumStep;
        _exclusionX = exclusionX;
        _exclusionY = exclusionY;
        _exclusionWidth = exclusionWidth;
        _exclusionHeight = exclusionHeight;
        _viewportRows = Math.Max(1, (int)Math.Floor((height + spacing) / StepY));
        _bottomRowOffset = exclusionWidth > 0 ? Math.Max(0, height - (_viewportRows * StepY - spacing)) : 0;
        Rows = Math.Max(_viewportRows, (int)Math.Ceiling(count / (double)Columns));
        var blocked = Enumerable.Range(0, _viewportRows * Columns).Count(cell => OverlapsExclusion(At(cell)));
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

    public DesktopGridPoint At(int cell)
    {
        var row = cell / Columns;
        return new DesktopGridPoint(cell % Columns * StepX,
            row * StepY + (row >= _viewportRows - 1 ? _bottomRowOffset : 0));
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
        var lastVisibleRow = _viewportRows - 1;
        var boundary = (lastVisibleRow - 0.5) * StepY + _bottomRowOffset / 2;
        var row = lastVisibleRow > 0 && point.Y < boundary
            ? (int)Math.Clamp(Math.Round(point.Y / StepY), 0, lastVisibleRow - 1)
            : (int)Math.Clamp(Math.Round((point.Y - _bottomRowOffset) / StepY), lastVisibleRow, Rows - 1);
        var column = (int)Math.Clamp(Math.Round(point.X / StepX), 0, Columns - 1);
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

        var column = target % Columns;
        var row = target / Columns;
        for (var radius = 1; radius < Columns + Rows; radius++)
        {
            for (var y = Math.Max(0, row - radius); y <= Math.Min(Rows - 1, row + radius); y++)
            {
                var distance = radius - Math.Abs(y - row);
                var left = column - distance;
                var right = column + distance;
                if (left >= 0 && !OverlapsExclusion(At(y * Columns + left)) && used.Add(y * Columns + left)) return At(y * Columns + left);
                if (right < Columns && !OverlapsExclusion(At(y * Columns + right)) && used.Add(y * Columns + right)) return At(y * Columns + right);
            }
        }

        return At(target);
    }
}
