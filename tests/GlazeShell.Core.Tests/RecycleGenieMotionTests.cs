using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests;

[TestClass]
public sealed class RecycleGenieMotionTests
{
    [TestMethod]
    public void LowerEdgeNarrowsFirstAndMiddleBendsInward()
    {
        const int width = 64;
        var frame = new byte[width * 96 * 4];
        var origin = new RectangleF(18, 8, 24, 28);
        var mouth = new PointF(35, 83);
        byte[] icon = [235, 180, 90, 255];
        Assert.IsTrue(RecycleGenieMotion.Render(frame, width, 96, origin, mouth, icon, 1, 1, 0));
        Assert.AreEqual(24, RowWidth(frame, width, 9));
        Assert.AreEqual(24, RowWidth(frame, width, 34));

        Assert.IsTrue(RecycleGenieMotion.Render(frame, width, 96, origin, mouth, icon, 1, 1, .42));
        var active = Enumerable.Range(0, 96).Where(y => RowWidth(frame, width, y) > 0).ToArray();
        Assert.IsGreaterThan(36, active[^1]);
        var upper = RowWidth(frame, width, active[2]);
        var middle = RowWidth(frame, width, active[active.Length / 2]);
        var lower = RowWidth(frame, width, active[^2]);
        Assert.IsGreaterThan(lower, middle);
        Assert.IsGreaterThan(middle, upper);
        Assert.IsLessThan((upper + lower) / 2d, (double)middle);
    }

    [TestMethod]
    public void LastFrameLeavesNoPixelsPastTheBin()
    {
        var frame = Enumerable.Repeat((byte)255, 64 * 96 * 4).ToArray();
        Assert.IsFalse(RecycleGenieMotion.Render(frame, 64, 96, new(18, 8, 24, 28),
            new(35, 83), [235, 180, 90, 255], 1, 1, 1));
        Assert.IsFalse(frame.AsSpan().ContainsAnyExcept((byte)0));
    }

    [TestMethod]
    public void RecycleUsesIdenticalWindowGeometryAndRetainsIconAlpha()
    {
        const int width = 64;
        const int height = 96;
        var origin = new RectangleF(18, 8, 24, 28);
        var mouth = new PointF(35, 83);
        byte[] icon = [0, 0, 0, 0, 60, 35, 18, 128, 45, 70, 125, 255, 0, 0, 0, 0];
        var recycled = new byte[width * height * 4];
        var minimized = new byte[recycled.Length];


        foreach (var progress in new[] { 0d, .24, .45, .72, .9, 1 })
        {
            var expected = WindowGenieMotion.Render(minimized, width, height, origin, mouth, icon, 2, 2, progress);
            var actual = RecycleGenieMotion.Render(recycled, width, height, origin, mouth, icon, 2, 2, progress);
            Assert.AreEqual(expected, actual);
            CollectionAssert.AreEqual(minimized, recycled);
            for (var index = 0; index < recycled.Length; index += 4)
            {
                var alpha = recycled[index + 3];
                Assert.IsTrue(recycled[index] <= alpha && recycled[index + 1] <= alpha && recycled[index + 2] <= alpha);
            }
        }
    }


    private static int RowWidth(byte[] frame, int width, int row) =>
        Enumerable.Range(0, width).Count(column => frame[(row * width + column) * 4 + 3] > 4);
}
