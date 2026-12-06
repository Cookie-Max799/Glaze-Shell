namespace GlazeShell.Core.Switching;

public readonly record struct OverviewCardRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Overlaps(OverviewCardRect other, double gap = 0) =>
        X < other.Right + gap && Right + gap > other.X &&
        Y < other.Bottom + gap && Bottom + gap > other.Y;

    public bool Contains(OverviewCardRect other) =>
        other.Width > 0 && other.Height > 0 &&
        other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;
}

public static class OverviewCardLayout
{
    public static OverviewCardRect[] Create(IReadOnlyList<double> aspects, int columns, int firstIndex,
        OverviewCardRect area, double gap, double titleHeight)
    {
        ArgumentNullException.ThrowIfNull(aspects);
        var count = aspects.Count;
        if (count == 0) return [];
        columns = Math.Clamp(columns, 1, count);
        var rows = (count + columns - 1) / columns;
        gap = Math.Min(gap, Math.Min(area.Width / (2 * (columns + 1)), area.Height / (4 * (rows + 1))));
        titleHeight = Math.Min(titleHeight, area.Height / (2 * rows));

        var widths = new double[count];
        var heights = new double[count];
        var rowWidths = new double[rows];
        var rowHeights = new double[rows];
        for (var i = 0; i < count; i++)
        {
            var aspect = double.IsFinite(aspects[i]) ? Math.Clamp(aspects[i], 0.6, 3) : 1.6;
            var weight = 1.0 / (1 + (firstIndex + i) * 0.38);
            widths[i] = Math.Sqrt(weight * aspect);
            heights[i] = Math.Sqrt(weight / aspect);
            var row = i / columns;
            rowWidths[row] += widths[i];
            rowHeights[row] = Math.Max(rowHeights[row], heights[i]);
        }

        var sumHeights = rowHeights.Sum();
        var scale = (area.Height - (rows + 1) * gap - rows * titleHeight) / sumHeights;
        for (var row = 0; row < rows; row++)
        {
            var rowCount = Math.Min(columns, count - row * columns);
            scale = Math.Min(scale, (area.Width - (rowCount + 1) * gap) / rowWidths[row]);
        }

        var layout = new OverviewCardRect[count];
        var totalHeight = scale * sumHeights + rows * titleHeight + (rows - 1) * gap;
        var y = area.Y + (area.Height - totalHeight) / 2;
        for (var row = 0; row < rows; row++)
        {
            var rowCount = Math.Min(columns, count - row * columns);
            var x = area.X + (area.Width - scale * rowWidths[row] - (rowCount - 1) * gap) / 2;
            for (var column = 0; column < rowCount; column++)
            {
                var i = row * columns + column;
                layout[i] = new OverviewCardRect(x, y, widths[i] * scale, heights[i] * scale + titleHeight);
                x += layout[i].Width + gap;
            }
            y += rowHeights[row] * scale + titleHeight + gap;
        }
        return layout;
    }

    public static bool TryKeepPlacement(OverviewCardRect[] layout, int index, OverviewCardRect area,
        OverviewCardRect saved, double gap)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (!area.Contains(saved)) return false;
        for (var i = 0; i < layout.Length; i++)
        {
            if (i != index && saved.Overlaps(layout[i], gap)) return false;
        }
        layout[index] = saved;
        return true;
    }
}
