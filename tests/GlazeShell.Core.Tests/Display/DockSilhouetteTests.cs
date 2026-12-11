using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockSilhouetteTests
{
    [TestMethod]
    public void OcclusionIncludesIconHeadroomButNotTheRestOfTheMonitor()
    {
        var glass = new Rectangle(450, 1031, 500, 49);
        var footprint = DockSilhouette.OcclusionFootprint(new Rectangle(450, 1015, 500, 65), 14);
        var windowBehindIcons = new Rectangle(540, 500, 300, 526);

        Assert.IsFalse(glass.IntersectsWith(windowBehindIcons));
        Assert.IsTrue(footprint.IntersectsWith(windowBehindIcons));
        Assert.IsFalse(footprint.IntersectsWith(new Rectangle(540, 500, 300, 501)));
        Assert.IsFalse(footprint.IntersectsWith(new Rectangle(960, 500, 300, 550)));
        Assert.AreEqual(glass.Bottom, footprint.Bottom);
    }

    [TestMethod]
    public void MagnifiedTileFitsReservedLayerAtCommonMonitorScales()
    {
        const int baseTile = 34;
        foreach (var scale in new[] { 0.65, 1, 1.25, 1.5, 2, 3 })
        {
            var top = (DockSilhouette.TilePaddingTopDips - DockSilhouette.TileHoverLiftDips -
                (DockSilhouette.TileHoverScale - 1) * baseTile) * scale;
            var reserve = (int)Math.Ceiling(DockSilhouette.ArtworkTopReserveDips(baseTile) * scale);
            Assert.IsGreaterThanOrEqualTo(2, top + reserve);
        }
    }

    [TestMethod]
    public void MagnifiedTileExtendsAboveGlassWithoutFillingTransparentHeadroom()
    {
        const int baseTile = 34;
        const int radius = 22;
        var glass = new Rectangle(0, (int)DockSilhouette.GlassInsetDips, 400, 48);
        var viewport = new Rectangle(8, 0, 384, 64);
        var top = (int)Math.Floor(DockSilhouette.TilePaddingTopDips -
            (DockSilhouette.TileHoverScale - 1) * baseTile - DockSilhouette.TileHoverLiftDips);
        var iconSize = (int)Math.Ceiling(baseTile * DockSilhouette.TileHoverScale);
        var raised = new Rectangle(176, top, iconSize, iconSize);
        var overflow = DockSilhouette.VisibleOverflow(raised, glass, viewport, radius);

        Assert.IsLessThan(glass.Top, overflow.Top);
        Assert.IsTrue(overflow.Contains(200, 8));
        Assert.IsFalse(DockSilhouette.ContainsGlass(glass, radius, 200, 8));
        Assert.IsFalse(overflow.Contains(44, 8));
        Assert.IsFalse(DockSilhouette.ContainsGlass(glass, radius, 0, glass.Top));
        Assert.IsTrue(DockSilhouette.ContainsGlass(glass, radius, 0, glass.Bottom - 1));
    }

    [TestMethod]
    public void RaisedIconMaskIncludesArtworkButNotItsTransparentSquare()
    {
        var glass = new Rectangle(0, 15, 80, 35);
        var viewport = new Rectangle(0, 0, 80, 50);
        var artwork = new Rectangle(20, 7, 16, 16);
        var pixels = new byte[4 * 4 * 4];
        pixels[(1 * 4 + 1) * 4 + 3] = 255;
        pixels[(1 * 4 + 3) * 4 + 3] = 255;
        var painted = new List<Rectangle>();

        DockSilhouette.CollectArtworkOverflow(painted, artwork, glass, viewport, 10, pixels, 4, 4);

        Assert.IsTrue(painted.Any(run => run.Contains(25, 12)));
        Assert.IsTrue(painted.Any(run => run.Contains(33, 12)));
        Assert.IsFalse(painted.Any(run => run.Contains(21, 12)));
        Assert.IsFalse(painted.Any(run => run.Contains(29, 12)));
        Assert.IsFalse(painted.Any(run => run.Contains(25, 8)));
        Assert.IsFalse(painted.Any(run => run.Contains(25, 16)));
    }

    [TestMethod]
    public void RaisedFallbackMaskPreservesRoundedArtworkAndScrollClipping()
    {
        var painted = new List<Rectangle>();
        DockSilhouette.CollectArtworkOverflow(painted,
            new Rectangle(8, 3, 32, 32), new Rectangle(0, 16, 80, 40),
            new Rectangle(12, 0, 24, 50), 10, [], 0, 0, 10);

        Assert.IsTrue(painted.Any(run => run.Contains(24, 3)));
        Assert.IsFalse(painted.Any(run => run.Contains(12, 3)));
        Assert.IsFalse(painted.Any(run => run.Contains(11, 12)));
        Assert.IsFalse(painted.Any(run => run.Contains(36, 12)));
    }

    [TestMethod]
    public void OverflowHonorsNarrowScrollViewportAndIdleTileLeavesNoMask()
    {
        var glass = new Rectangle(0, 16, 145, 48);
        var viewport = new Rectangle(8, 0, 129, 64);
        var idle = new Rectangle(40, 25, 34, 34);
        Assert.AreEqual(Rectangle.Empty, DockSilhouette.VisibleOverflow(idle, glass, viewport, 22));

        var raised = new Rectangle(-14, 5, 48, 48);
        var overflow = DockSilhouette.VisibleOverflow(raised, glass, viewport, 22);
        Assert.AreEqual(8, overflow.Left);
        Assert.IsFalse(overflow.Contains(7, 9));
        Assert.IsTrue(overflow.Contains(15, 9));
    }

    [TestMethod]
    public void HoverEnvelopeStaysFixedAcrossTransparentArtworkPixels()
    {
        var dock = new Rectangle(0, 0, 400, 60);
        Assert.IsTrue(DockSilhouette.HoldsHover(dock, 12, 8, 150, -5));
        Assert.IsTrue(DockSilhouette.HoldsHover(dock, 12, 8, -8, 10));
        Assert.IsFalse(DockSilhouette.HoldsHover(dock, 12, 8, -13, 10));
        Assert.IsFalse(DockSilhouette.HoldsHover(dock, 12, 8, 150, -9));
        Assert.IsFalse(DockSilhouette.HoldsHover(dock, 12, 8, 150, 60));
    }
}
