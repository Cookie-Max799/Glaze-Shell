using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class ShelfPreviewFrameTests
{
    [TestMethod]
    [DataRow(360, 204)]
    [DataRow(240, 430)]
    [DataRow(832, 160)]
    [DataRow(445, 271)]
    public void DesktopFrameFitsWithoutChangingItsAspectOnResize(int width, int height)
    {
        var fit = ShelfPreviewFrame.Fit(1280, 720, width, height);
        Assert.IsTrue(fit.Width <= width + 1e-8 && fit.Height <= height + 1e-8);
        Assert.AreEqual(16d / 9, fit.Width / fit.Height, 1e-8);
        Assert.IsTrue(Math.Abs(fit.Width - width) < 1e-8 || Math.Abs(fit.Height - height) < 1e-8);
    }

    [TestMethod]
    public void TallApplicationFootageKeepsItsOwnAspect()
    {
        var fit = ShelfPreviewFrame.Fit(600, 1100, 320, 204);
        Assert.AreEqual(204d, fit.Height, 1e-8);
        Assert.AreEqual(600d / 1100, fit.Width / fit.Height, 1e-8);
    }
}
