using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockClickGestureTests
{
    [TestMethod]
    public void ReleaseUsesOriginalTargetEvenWhenPaintingMovesToAnotherLayer()
    {
        var route = new DockClickGesture<string>();
        route.Press(DockPointerButton.Primary, "Calculator", 40, 100, 1000);
        Assert.AreEqual("Calculator", route.Release(DockPointerButton.Primary, 41, 101, 6, 1050));
        Assert.IsNull(route.Release(DockPointerButton.Primary, 41, 101, 6, 1051));
    }

    [TestMethod]
    public void DragAndOrphanedReleaseDoNotActivateAnApplication()
    {
        var route = new DockClickGesture<string>();
        route.Press(DockPointerButton.Primary, "Calculator", 40, 100, 0);
        Assert.IsNull(route.Release(DockPointerButton.Primary, 60, 100, 6, 50));
        route.Press(DockPointerButton.Context, "Calculator", 40, 100, 100);
        Assert.IsNull(route.Release(DockPointerButton.Context, 40, 100, 6, 5000));
        route.Press(DockPointerButton.Primary, "Calculator", 40, 100, 6000);
        route.Cancel();
        Assert.IsNull(route.Release(DockPointerButton.Primary, 40, 100, 6, 6001));
    }
}
