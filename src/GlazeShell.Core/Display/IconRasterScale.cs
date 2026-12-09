namespace GlazeShell.Core.Display;

public static class IconRasterScale
{
    public static int DesktopSourceEdge(double iconDips, double monitorScale)
    {
        var target = iconDips * monitorScale * 1.25;
        return target <= 96 ? 96 : target <= 128 ? 128 : target <= 192 ? 192 : 256;
    }

    public static (int Width, int Height, byte[] Pixels) Enlarge(byte[] source, int width, int height, int requestedEdge)
    {
        var edge = Math.Max(width, height);
        if (width <= 0 || height <= 0 || edge >= requestedEdge || edge >= 96)
            return (width, height, source);

        var scale = Math.Min(2.0, requestedEdge / (double)edge);
        var targetWidth = Math.Max(width, (int)Math.Round(width * scale));
        var targetHeight = Math.Max(height, (int)Math.Round(height * scale));
        var result = new byte[checked(targetWidth * targetHeight * 4)];
        var xs = Weights(width, targetWidth);
        var ys = Weights(height, targetHeight);
        for (var y = 0; y < targetHeight; y++)
        for (var x = 0; x < targetWidth; x++)
        {
            var output = (y * targetWidth + x) * 4;
            var alpha = Sample(3, source, width, xs[x], ys[y]);
            result[output + 3] = (byte)alpha;
            for (var channel = 0; channel < 3; channel++)
                result[output + channel] = (byte)Math.Min(alpha, Sample(channel, source, width, xs[x], ys[y]));
        }
        return (targetWidth, targetHeight, result);
    }

    private static SampleWeight[][] Weights(int source, int target)
    {
        var table = new SampleWeight[target][];
        for (var index = 0; index < target; index++)
        {
            var point = (index + .5) * source / target - .5;
            var anchor = (int)Math.Floor(point);
            table[index] = new SampleWeight[4];
            for (var slot = 0; slot < 4; slot++)
            {
                var cell = anchor + slot - 1;
                var d = Math.Abs(point - cell);
                var value = d < 1 ? ((1.5 * d - 2.5) * d) * d + 1
                    : d < 2 ? ((-.5 * d + 2.5) * d - 4) * d + 2 : 0;
                table[index][slot] = new(Math.Clamp(cell, 0, source - 1), value);
            }
        }
        return table;
    }

    private static int Sample(int channel, byte[] pixels, int stride, SampleWeight[] x, SampleWeight[] y)
    {
        var sum = 0.0;
        var min = 255;
        var max = 0;
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
        {
            var value = pixels[(y[row].Index * stride + x[column].Index) * 4 + channel];
            sum += value * x[column].Weight * y[row].Weight;
            if (row is 1 or 2 && column is 1 or 2)
            {
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }
        return Math.Clamp((int)Math.Round(sum), min, max);
    }

    private readonly record struct SampleWeight(int Index, double Weight);
}
