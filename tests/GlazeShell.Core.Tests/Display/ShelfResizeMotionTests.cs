using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfResizeMotionTests
{
    [TestMethod]
    public void ResizeSettlesWithoutJumpingPastTheTarget()
    {
        var motion = new ShelfResizeMotion(370, 194);
        var goal = new ShelfPreviewSize(610, 329);
        var previous = 370;
        var settled = false;
        for (var i = 0; i < 10 && !settled; i++)
        {
            var next = motion.Advance(goal, 16, false, out settled);
            Assert.IsTrue(next.Width > previous && next.Width <= goal.Width);
            previous = next.Width;
        }
        Assert.IsTrue(settled);
        Assert.AreEqual(goal.Width, previous);
    }

    [TestMethod]
    public void ReversalAndReducedMotionKeepTheLatestTarget()
    {
        var motion = new ShelfResizeMotion(370, 194);
        var first = motion.Advance(new(620, 340), 16, false, out var settled);
        Assert.IsFalse(settled);
        var reversed = motion.Advance(new(280, 143), 16, false, out settled);
        Assert.IsLessThan(first.Width, reversed.Width);
        Assert.IsGreaterThan(280, reversed.Width);
        var final = motion.Advance(new(430, 227), 16, true, out settled);
        Assert.IsTrue(settled);
        Assert.AreEqual(new ShelfPreviewSize(430, 227), final);
    }
}
