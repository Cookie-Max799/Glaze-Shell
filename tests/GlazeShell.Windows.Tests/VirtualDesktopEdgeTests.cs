using GlazeShell.Windows.Switching;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class VirtualDesktopEdgeTests
{
    private static readonly Guid First = new("dddddddd-0000-0000-0000-000000000001");
    private static readonly Guid Middle = new("dddddddd-0000-0000-0000-000000000002");
    private static readonly Guid Last = new("dddddddd-0000-0000-0000-000000000003");

    [TestMethod]
    public void ExistingNeighborsTakePriorityInBothDirections()
    {
        VirtualDesktopSlot[] slots = [new("First", false, First), new("Middle", true, Middle), new("Last", false, Last)];

        Assert.AreEqual((First, false), VirtualDesktopStrip.ResolveEdgeTarget(slots, -1));
        Assert.AreEqual((Last, false), VirtualDesktopStrip.ResolveEdgeTarget(slots, 1));
    }

    [TestMethod]
    public void ANewDesktopCanBeInsertedOnEitherSideOfTheOnlyDesktop()
    {
        VirtualDesktopSlot[] slots = [new("First", true, First)];

        Assert.AreEqual((First, true), VirtualDesktopStrip.ResolveEdgeTarget(slots, -1));
        Assert.AreEqual((First, true), VirtualDesktopStrip.ResolveEdgeTarget(slots, 1));
    }

    [TestMethod]
    public void TheFirstAndLastDesktopPermitNewDesktopsOnlyOnTheOutside()
    {
        VirtualDesktopSlot[] first = [new("First", true, First), new("Last", false, Last)];
        VirtualDesktopSlot[] last = [new("First", false, First), new("Last", true, Last)];

        Assert.AreEqual((First, true), VirtualDesktopStrip.ResolveEdgeTarget(first, -1));
        Assert.AreEqual((Last, false), VirtualDesktopStrip.ResolveEdgeTarget(first, 1));
        Assert.AreEqual((First, false), VirtualDesktopStrip.ResolveEdgeTarget(last, -1));
        Assert.AreEqual((Last, true), VirtualDesktopStrip.ResolveEdgeTarget(last, 1));
    }

    [TestMethod]
    public void UnavailableOrAmbiguousTopologyCannotCreateADesktop()
    {
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("Fallback", true, CanEdit: false)], -1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("Fallback", true, First, CanEdit: false)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("Unknown", true)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("Invalid", true, Guid.Empty)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("First", false, First)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("First", true, First), new("Last", true, Last)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("First", true, First), new("Unknown adjacent", false)], 1));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("First", true, First)], 0));
        Assert.IsNull(VirtualDesktopStrip.ResolveEdgeTarget([new("First", true, First)], 2));
    }
}
