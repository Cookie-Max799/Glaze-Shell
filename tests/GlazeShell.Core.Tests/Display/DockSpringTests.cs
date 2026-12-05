using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockSpringTests
{
    [TestMethod]
    public void DockSpringFollowsTheSameCurveAtDifferentFrameRates()
    {
        const double target = 1.4;
        var start = new DockSpring(1);
        var at60Hz = start;
        for (var frame = 0; frame < 12; frame++)
            at60Hz = at60Hz.Advance(target, 1.0 / 60);

        var at30Hz = start;
        for (var frame = 0; frame < 6; frame++)
            at30Hz = at30Hz.Advance(target, 1.0 / 30);

        Assert.AreEqual(at60Hz.Position, at30Hz.Position, 0.000001);
        Assert.IsGreaterThan(1.38, at60Hz.Position);
        Assert.IsLessThanOrEqualTo(target, at60Hz.Position);
        Assert.IsTrue(at60Hz.Advance(target, 0.2).IsSettled(target, 0.002));
    }

    [TestMethod]
    public void DockSpringCanRetargetWithoutDroppingPositionOrVelocity()
    {
        var enlarged = new DockSpring(1).Advance(1.4, 0.07);
        Assert.AreEqual(enlarged, enlarged.Advance(1, 0));
        Assert.IsGreaterThan(0.0, enlarged.Velocity);

        var settled = enlarged.Advance(1, 0.5);
        Assert.IsTrue(settled.IsSettled(1, 0.002));
    }
}
