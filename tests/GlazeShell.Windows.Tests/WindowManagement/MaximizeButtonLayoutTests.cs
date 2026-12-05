using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Tests.WindowManagement;

[TestClass]
public sealed class MaximizeButtonLayoutTests
{
    [TestMethod]
    public void LeftAndRightFillOddWidthOnMonitorLeftOfPrimary()
    {
        var work = new PixelRect(-1920, 40, 1919, 1040);

        Assert.AreEqual(new PixelRect(-1920, 40, 959, 1040), MaximizeButtonHitTest.GetHalf(work, -1));
        Assert.AreEqual(new PixelRect(-961, 40, 960, 1040), MaximizeButtonHitTest.GetHalf(work, 1));
    }
}
