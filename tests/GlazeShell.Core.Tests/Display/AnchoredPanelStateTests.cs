using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class AnchoredPanelStateTests
{
    [TestMethod]
    public void RepeatedAnchorPressCancelsAnOpeningPanelBeforeItsPrewarmCompletes()
    {
        var panel = new AnchoredPanelState();
        var opening = panel.BeginOpen();
        Assert.IsNotNull(opening);
        Assert.IsTrue(panel.WantsOpen);
        Assert.IsNull(panel.BeginOpen());

        var closing = panel.BeginClose();
        Assert.IsNotNull(closing);
        Assert.IsFalse(panel.WantsOpen);
        Assert.IsFalse(panel.IsCurrent(opening.Value));
        Assert.IsNull(panel.BeginClose());
    }

    [TestMethod]
    public void ThirdPressReversesClosingWithoutTheOldAnimationHidingTheReopenedPanel()
    {
        var panel = new AnchoredPanelState();
        var opening = panel.BeginOpen();
        var closing = panel.BeginClose();
        var reopening = panel.BeginOpen();

        Assert.IsNotNull(opening);
        Assert.IsNotNull(closing);
        Assert.IsNotNull(reopening);
        Assert.IsFalse(panel.IsCurrent(opening.Value));
        Assert.IsFalse(panel.IsCurrent(closing.Value));
        Assert.IsTrue(panel.IsCurrent(reopening.Value));
        Assert.IsTrue(panel.WantsOpen);
    }
}
