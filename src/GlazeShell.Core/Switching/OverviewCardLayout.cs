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
    public static int FindDirectionalNeighbor(ReadOnlySpan<OverviewCardRect> cards, int selected, int direction, bool vertical)
    {
        var origin = cards[selected];
        var best = selected;
        var bestAligned = false;
        var bestDistance = double.PositiveInfinity;
        for (var index = 0; index < cards.Length; index++)
        {
            var card = cards[index];
            var x = card.X + card.Width / 2 - (origin.X + origin.Width / 2);
            var y = card.Y + card.Height / 2 - (origin.Y + origin.Height / 2);
            var forward = (vertical ? y : x) * direction;
            var sideways = Math.Abs(vertical ? x : y);
            if (forward <= 0) continue;

            var aligned = vertical
                ? card.X < origin.Right && card.Right > origin.X
                : card.Y < origin.Bottom && card.Bottom > origin.Y;
            if (!aligned && (bestAligned || forward < sideways)) continue;

            var distance = x * x + y * y;
            if (aligned == bestAligned && distance >= bestDistance) continue;
            best = index;
            bestAligned = aligned;
            bestDistance = distance;
        }

        return best;
    }

    public static OverviewCardRect FitPreview(OverviewCardRect area, double aspect)
    {
        if (!double.IsFinite(aspect) || aspect <= 0) aspect = 1.6;
        var width = Math.Min(area.Width, area.Height * aspect);
        var height = Math.Min(area.Height, area.Width / aspect);
        return new(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    public static double[] UsageScales(IReadOnlyList<int> visits)
    {
        if (visits.Count == 0) return [];
        var peak = visits.Max();
        return visits.Select((count, index) => peak > 1
            ? 0.84 + 0.32 * Math.Log(1d + Math.Clamp(count, 0, peak)) / Math.Log(1d + peak)
            : 0.89 + 0.22 / (1 + index * 0.45)).ToArray();
    }

    public static OverviewCardRect[] Create(IReadOnlyList<double> aspects, int columns,
        OverviewCardRect area, double gap, double titleHeight, IReadOnlyList<double>? scales = null, double maximumGap = double.PositiveInfinity)
    {
        ArgumentNullException.ThrowIfNull(aspects);
        var count = aspects.Count;
        if (count == 0) return [];
        columns = Math.Clamp(columns, 1, count);
        var rows = (count + columns - 1) / columns;
        gap = Math.Min(gap, Math.Min(area.Width / (2 * (columns + 1)), area.Height / (4 * (rows + 1))));
        titleHeight = Math.Min(titleHeight, area.Height / (2 * rows));

        var ratios = new double[count];
        var weights = new double[count];
        var rowRatios = new double[rows];
        var rowPeaks = new double[rows];
        var rowHeights = new double[rows];
        for (var i = 0; i < count; i++)
        {
            ratios[i] = double.IsFinite(aspects[i]) && aspects[i] > 0 ? Math.Clamp(aspects[i], 0.1, 10) : 1.6;
            var row = i / columns;
            var scale = scales is not null && i < scales.Count ? scales[i] : 1;
            var weight = double.IsFinite(scale) ? Math.Clamp(scale, 0.8, 1.2) : 1;
            weights[i] = weight;
            rowRatios[row] += ratios[i] * weight;
            rowPeaks[row] = Math.Max(rowPeaks[row], weight);
        }

        // Fill the vertical budget evenly, returning unused height from
        // width-limited rows to the other rows. A single wide window no
        // longer makes every other thumbnail smaller.
        var remainingHeight = area.Height - (rows + 1) * gap - rows * titleHeight;
        for (var row = 0; row < rows; row++)
        {
            var rowCount = Math.Min(columns, count - row * columns);
            rowHeights[row] = (area.Width - (rowCount + 1) * gap) * rowPeaks[row] / rowRatios[row];
        }
        var remainingWeight = rowPeaks.Sum();
        foreach (var row in Enumerable.Range(0, rows).OrderBy(row => rowHeights[row] / rowPeaks[row]).ToArray())
        {
            rowHeights[row] = Math.Min(rowHeights[row], remainingHeight * rowPeaks[row] / remainingWeight);
            remainingHeight -= rowHeights[row];
            remainingWeight -= rowPeaks[row];
        }

        var layout = new OverviewCardRect[count];
        maximumGap = Math.Max(gap, maximumGap);
        var totalCardHeight = rowHeights.Sum() + rows * titleHeight;
        var rowGap = Math.Clamp((area.Height - totalCardHeight) / (rows + 1), gap, maximumGap);
        var y = area.Y + (area.Height - totalCardHeight - (rows - 1) * rowGap) / 2;
        for (var row = 0; row < rows; row++)
        {
            var rowCount = Math.Min(columns, count - row * columns);
            var height = rowHeights[row];
            var scale = height / rowPeaks[row];
            var rowWidth = scale * rowRatios[row];
            var columnGap = Math.Clamp((area.Width - rowWidth) / (rowCount + 1), gap, maximumGap);
            var x = area.X + (area.Width - rowWidth - (rowCount - 1) * columnGap) / 2;
            for (var column = 0; column < rowCount; column++)
            {
                var i = row * columns + column;
                var previewHeight = scale * weights[i];
                layout[i] = new OverviewCardRect(x, y + (height - previewHeight) / 2,
                    ratios[i] * previewHeight, previewHeight + titleHeight);
                x += layout[i].Width + columnGap;
            }
            y += height + titleHeight + rowGap;
        }
        return layout;
    }

    /// <summary>Stops a bottom-right resize at first contact without moving its anchor.</summary>
    public static OverviewCardRect LimitResize(OverviewCardRect start, double desiredWidth, double desiredHeight,
        OverviewCardRect area, IEnumerable<OverviewCardRect> obstacles)
    {
        var minWidth = Math.Min(110, start.Width);
        var minHeight = Math.Min(75, start.Height);
        var width = Math.Clamp(desiredWidth, minWidth, Math.Max(minWidth, area.Right - start.X));
        var height = Math.Clamp(desiredHeight, minHeight, Math.Max(minHeight, area.Bottom - start.Y));
        var dw = width - start.Width;
        var dh = height - start.Height;
        var limit = 1.0;
        foreach (var obstacle in obstacles)
        {
            if (obstacle.Right <= start.X || obstacle.Bottom <= start.Y) continue;
            if (start.Overlaps(obstacle))
            {
                // Older hand-positioned cards may overlap. Let the user
                // shrink out of the overlap, but never expand it further.
                dw = Math.Min(0, dw);
                dh = Math.Min(0, dh);
                continue;
            }

            var enter = 0.0;
            var exit = limit;
            if (OverlapInterval(start.Right, dw, obstacle.X, ref enter, ref exit) &&
                OverlapInterval(start.Bottom, dh, obstacle.Y, ref enter, ref exit))
                limit = enter;
        }

        return start with { Width = start.Width + dw * limit, Height = start.Height + dh * limit };
    }

    private static bool OverlapInterval(double edge, double delta, double boundary, ref double enter, ref double exit)
    {
        if (delta == 0) return edge > boundary;
        var crossing = (boundary - edge) / delta;
        if (delta > 0) enter = Math.Max(enter, crossing);
        else exit = Math.Min(exit, crossing);
        return enter < exit;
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
