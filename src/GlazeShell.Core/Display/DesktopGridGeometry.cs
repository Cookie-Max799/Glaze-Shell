namespace GlazeShell.Core.Display;

public readonly record struct DesktopGridPoint(double X, double Y);

public sealed record DesktopGridPlacement(string Key, double X, double Y);

public enum DesktopGridSort { Layout, Name, Size, Type, Modified }

public sealed record DesktopGridPreferences
{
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
    public DesktopGridGeometry(double width, double height, int count, int iconSize, int spacing)
    {
        TileWidth = iconSize + 52;
        TileHeight = iconSize + 62;
        StepX = TileWidth + spacing;
        StepY = TileHeight + spacing;
        Width = Math.Max(TileWidth, width);
        Columns = Math.Max(1, (int)Math.Floor((Width + spacing) / StepX));
        Rows = Math.Max(Math.Max(1, (int)Math.Ceiling(count / (double)Columns)),
            (int)Math.Floor((height + spacing) / StepY));
        Height = Math.Max(height, Rows * StepY - spacing);
    }

    public double TileWidth { get; }
    public double TileHeight { get; }
    public double StepX { get; }
    public double StepY { get; }
    public double Width { get; }
    public double Height { get; }
    public int Columns { get; }
    public int Rows { get; }

    public DesktopGridPoint Clamp(DesktopGridPoint position) => new(
        Math.Clamp(position.X, 0, Width - TileWidth),
        Math.Clamp(position.Y, 0, Height - TileHeight));

    public DesktopGridPoint At(int cell) => new(cell % Columns * StepX, cell / Columns * StepY);

    public int Cell(DesktopGridPoint point) =>
        (int)Math.Clamp(Math.Round(point.Y / StepY), 0, Rows - 1) * Columns +
        (int)Math.Clamp(Math.Round(point.X / StepX), 0, Columns - 1);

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
                    result[key] = snap ? Reserve(point, used) : Clamp(point);
                    if (!snap) used.Add(Cell(result[key]));
                }
            }
        }

        var next = 0;
        foreach (var key in order)
        {
            if (!result.ContainsKey(key))
            {
                while (!used.Add(next)) next++;
                result[key] = At(next++);
            }
        }
        return result;
    }

    public DesktopGridPoint Reserve(DesktopGridPoint position, HashSet<int> used)
    {
        var target = Cell(position);
        if (used.Add(target))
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
                if (left >= 0 && used.Add(y * Columns + left)) return At(y * Columns + left);
                if (right < Columns && used.Add(y * Columns + right)) return At(y * Columns + right);
            }
        }

        return At(target);
    }
}
