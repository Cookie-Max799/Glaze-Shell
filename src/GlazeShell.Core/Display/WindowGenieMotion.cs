using System.Buffers;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace GlazeShell.Core.Display;

public static class WindowGenieMotion
{
    public const int DurationMs = 360;
    public const int MaximumPixels = 9_000_000;

    public static bool Render(Span<byte> pixels, int width, int height, RectangleF start, PointF dock,
        ReadOnlySpan<byte> snapshot, int imageWidth, int imageHeight, double progress)
    {
        if (width <= 0 || height <= 0 || (long)width * height > pixels.Length / 4) return false;
        var viewport = new Rectangle(0, 0, width, height);
        return new Frame(start, dock, progress).RenderTo(pixels, width, viewport, snapshot, imageWidth, imageHeight);
    }

    public readonly struct Frame
    {
        private readonly double _top;
        private readonly double _bottom;
        private readonly double _topCenter;
        private readonly double _bottomCenter;
        private readonly double _width;
        private readonly double _pinch;
        private readonly double _radius;
        private readonly double _opacity;

        public Frame(RectangleF start, PointF dock, double progress)
        {
            if (start.Width <= 0 || start.Height <= 0 || !double.IsFinite(progress) ||
                !float.IsFinite(start.Left) || !float.IsFinite(start.Top) ||
                !float.IsFinite(start.Right) || !float.IsFinite(start.Bottom) ||
                !float.IsFinite(dock.X) || !float.IsFinite(dock.Y)) return;

            var t = Math.Clamp(progress, 0, 1);
            if (t >= 1) return;
            var topPhase = Math.Clamp((t - .32) / .68, 0, 1);
            var topTravel = topPhase * topPhase * topPhase;
            var bottomTravel = Ease((t - .07) / .68);
            _top = Lerp(start.Top, dock.Y, topTravel);
            _bottom = Math.Max(_top + 1, Lerp(start.Bottom, dock.Y, bottomTravel));
            var center = start.Left + start.Width * .5;
            _topCenter = Lerp(center, dock.X, topTravel);
            _bottomCenter = Lerp(center, dock.X, bottomTravel);
            _width = start.Width * (1 - .97 * Ease((t - .46) / .54));
            _pinch = .965 * Ease(t / .36);
            _radius = Math.Min(16, Math.Min(start.Width, start.Height) * .045) * Ease(t / .22);
            _opacity = 1 - Ease((t - .80) / .20);
        }

        public Rectangle Bounds
        {
            get
            {
                if (_opacity <= 0) return Rectangle.Empty;
                var top = (int)Math.Floor(_top);
                var bottom = (int)Math.Ceiling(_bottom);
                var left = double.PositiveInfinity;
                var right = double.NegativeInfinity;
                for (var y = top; y < bottom; y++)
                {
                    var row = GetRow(y);
                    left = Math.Min(left, row.Left);
                    right = Math.Max(right, row.Right);
                }
                return Rectangle.FromLTRB((int)Math.Floor(left), top, (int)Math.Ceiling(right), bottom);
            }
        }

        public bool RenderTo(Span<byte> pixels, int stride, Rectangle viewport,
            ReadOnlySpan<byte> snapshot, int imageWidth, int imageHeight)
        {
            if (viewport.Width <= 0 || viewport.Height <= 0 || stride < viewport.Width ||
                (long)stride * (viewport.Height - 1) + viewport.Width > pixels.Length / 4 ||
                imageWidth <= 0 || imageHeight <= 0 || (long)imageWidth * imageHeight > snapshot.Length / 4)
                return false;

            var output = MemoryMarshal.Cast<byte, uint>(pixels);
            var input = MemoryMarshal.Cast<byte, uint>(snapshot);
            var filtered = ArrayPool<uint>.Shared.Rent(imageWidth);
            var painted = false;
            try
            {
                for (var y = viewport.Top; y < viewport.Bottom; y++)
                {
                    var destination = output.Slice((y - viewport.Top) * stride, viewport.Width);
                    if (_opacity <= 0 || y + 1 <= _top || y >= _bottom)
                    {
                        destination.Clear();
                        continue;
                    }

                    var row = GetRow(y);
                    var first = Math.Max(viewport.Left, (int)Math.Floor(row.Left));
                    var last = Math.Min(viewport.Right, (int)Math.Ceiling(row.Right));
                    if (first >= last)
                    {
                        destination.Clear();
                        continue;
                    }

                    destination[..(first - viewport.Left)].Clear();
                    destination[(last - viewport.Left)..].Clear();
                    destination = destination.Slice(first - viewport.Left, last - first);
                    var sy = Math.Clamp((y + .5 - _top) / (_bottom - _top) * imageHeight - .5, 0, imageHeight - 1);
                    var iy = (int)sy;
                    var fy = (uint)((sy - iy) * 256);
                    var upper = input.Slice(iy * imageWidth, imageWidth);
                    var lower = input.Slice(Math.Min(iy + 1, imageHeight - 1) * imageWidth, imageWidth);
                    if (fy != 0 && destination.Length >= imageWidth)
                    {
                        for (var x = 0; x < imageWidth; x++) filtered[x] = Blend(upper[x], lower[x], fy);
                        upper = filtered.AsSpan(0, imageWidth);
                        fy = 0;
                    }

                    var sampleLeft = (row.FirstLeft + row.SecondLeft) * .5;
                    var sampleWidth = (row.FirstRight + row.SecondRight) * .5 - sampleLeft;
                    const long unit = 1L << 16;
                    var step = (long)Math.Round(imageWidth * unit / sampleWidth);
                    var position = (long)Math.Round(((first + .5 - sampleLeft) * imageWidth / sampleWidth - .5) * unit);
                    var maximum = (imageWidth - 1L) * unit;
                    var solidStart = Math.Clamp((int)Math.Ceiling(Math.Max(row.FirstLeft, row.SecondLeft)) - first,
                        0, destination.Length);
                    var solidEnd = Math.Clamp((int)Math.Floor(Math.Min(row.FirstRight, row.SecondRight)) - first,
                        solidStart, destination.Length);
                    var alpha = _opacity * row.Coverage * 256;
                    var solidAlpha = (uint)alpha;
                    var vectorLength = 0;
                    if (Avx2.IsSupported && fy == 0 && solidAlpha == 256 && solidEnd - solidStart >= Vector256<int>.Count)
                    {
                        vectorLength = SampleOpaqueRun(destination[solidStart..solidEnd], upper,
                            position + solidStart * step, step, maximum);
                    }
                    for (var x = 0; x < destination.Length; x++, position += step)
                    {
                        if (x == solidStart && vectorLength > 0)
                        {
                            x += vectorLength;
                            position += vectorLength * step;
                            if (x >= destination.Length) break;
                        }
                        var value = Sample(upper, lower, fy, Math.Clamp(position, 0, maximum));
                        var weight = solidAlpha;
                        if (x < solidStart || x >= solidEnd)
                        {
                            var screenX = first + x;
                            var rightCoverage = SweepCoverage(screenX, row.FirstRight, row.SecondRight);
                            var leftCoverage = SweepCoverage(screenX, row.FirstLeft, row.SecondLeft);
                            weight = (uint)(alpha * Math.Clamp(rightCoverage - leftCoverage, 0, 1));
                        }
                        destination[x] = weight == 256 ? value : Blend(0, value, weight);
                    }
                    painted = true;
                }
            }
            finally { ArrayPool<uint>.Shared.Return(filtered, clearArray: true); }
            return painted;
        }

        private Row GetRow(int y)
        {
            var start = Math.Max(y, _top);
            var end = Math.Min(y + 1, _bottom);
            var thickness = end - start;
            var (firstLeft, firstRight) = GetEdges(start);
            var (secondLeft, secondRight) = GetEdges(end);
            return new Row(firstLeft, firstRight, secondLeft, secondRight, thickness);
        }

        private (double Left, double Right) GetEdges(double y)
        {
            var v = (y - _top) / (_bottom - _top);
            var remaining = 1 - v;
            var half = _width * .5 * (1 - _pinch * (1 - remaining * remaining * remaining));
            var center = Lerp(_topCenter, _bottomCenter, Ease(v));
            var radius = Math.Min(_radius, Math.Min(half * .8, (_bottom - _top) * .5));
            var corner = radius - Math.Min(y - _top, _bottom - y);
            if (corner > 0) half -= radius - Math.Sqrt(Math.Max(0, radius * radius - corner * corner));
            return (center - half, center + half);
        }

        private readonly record struct Row(double FirstLeft, double FirstRight, double SecondLeft,
            double SecondRight, double Coverage)
        {
            internal double Left => Math.Min(FirstLeft, SecondLeft);
            internal double Right => Math.Max(FirstRight, SecondRight);
        }
    }

    private static double SweepCoverage(int x, double first, double second)
    {
        var low = Math.Min(first, second) - x;
        var high = Math.Max(first, second) - x;
        if (high <= 0) return 0;
        if (low >= 1) return 1;
        if (low >= 0 && high <= 1) return (low + high) * .5;
        return (IntegratedCoverage(high) - IntegratedCoverage(low)) / (high - low);
    }

    private static double IntegratedCoverage(double x) =>
        x <= 0 ? 0 : x >= 1 ? x - .5 : x * x * .5;

    private static uint Sample(ReadOnlySpan<uint> upper, ReadOnlySpan<uint> lower, uint fy, long position)
    {
        var index = (int)(position >> 16);
        var next = Math.Min(index + 1, upper.Length - 1);
        var fx = (uint)((position >> 8) & 255);
        var top = Blend(upper[index], upper[next], fx);
        return fy == 0 ? top : Blend(top, Blend(lower[index], lower[next], fx), fy);
    }

    private static unsafe int SampleOpaqueRun(Span<uint> output, ReadOnlySpan<uint> input,
        long start, long step, long maximum)
    {
        var count = output.Length - output.Length % Vector256<int>.Count;
        if (maximum > int.MaxValue || start < int.MinValue || start + (count - 1) * step > int.MaxValue ||
            step > int.MaxValue / Vector256<int>.Count) return 0;

        var offsets = Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7) * Vector256.Create((int)step);
        var positions = offsets + Vector256.Create((int)start);
        var increment = Vector256.Create((int)step * Vector256<int>.Count);
        var limit = Vector256.Create((int)maximum);
        var lastIndex = Vector256.Create(input.Length - 1);
        var phaseMask = Vector256.Create(255u);
        var lanes = Vector256.Create(0xff00ffu);
        var full = Vector256.Create(256u);

        fixed (uint* source = input)
        {
            for (var x = 0; x < count; x += Vector256<int>.Count)
            {
                var sample = Vector256.Min(Vector256.Max(positions, Vector256<int>.Zero), limit);
                var index = sample >> 16;
                var next = Vector256.Min(index + Vector256<int>.One, lastIndex);
                var a = Avx2.GatherVector256((int*)source, index, 4).AsUInt32();
                var b = Avx2.GatherVector256((int*)source, next, 4).AsUInt32();
                var weight = (sample.AsUInt32() >> 8) & phaseMask;
                var low = (((a & lanes) * (full - weight) + (b & lanes) * weight) >> 8) & lanes;
                var high = ((((a >> 8) & lanes) * (full - weight) + ((b >> 8) & lanes) * weight) >> 8) & lanes;
                (low | (high << 8)).CopyTo(output[x..]);
                positions += increment;
            }
        }
        return count;
    }

    private static double Lerp(double a, double b, double f) => a + (b - a) * f;

    private static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static uint Blend(uint a, uint b, uint weight)
    {
        const uint lanes = 0xff00ff;
        var left = 256 - weight;
        var low = (((a & lanes) * left + (b & lanes) * weight) >> 8) & lanes;
        var high = (((a >> 8 & lanes) * left + (b >> 8 & lanes) * weight) >> 8) & lanes;
        return low | high << 8;
    }
}
