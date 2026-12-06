using System.Drawing;
using GlazeShell.Core.Display;

namespace GlazeShell.Core.Tests.Display;

[TestClass]
public sealed class DockArtworkBlendTests
{
    [TestMethod]
    public void MagnifiedArtworkKeepsAntialiasingAndLeavesEmptyBackgroundTransparent()
    {
        var pixels = new byte[8 * 8 * 4];
        var icon = new byte[] { 0, 0, 0, 0, 64, 32, 16, 128 };
        Assert.IsTrue(DockArtworkBlend.Render(pixels, 8, new Rectangle(1, 0, 4, 6),
            new Rectangle(0, 0, 8, 8), new Rectangle(0, 4, 8, 4), 0, icon, 2, 1, 1));

        Assert.AreEqual((byte)0, pixels[(1 * 8 + 1) * 4 + 3]);
        Assert.AreEqual((byte)32, pixels[(1 * 8 + 2) * 4 + 3]);
        Assert.AreEqual((byte)128, pixels[(1 * 8 + 4) * 4 + 3]);
        Assert.AreEqual((byte)64, pixels[(1 * 8 + 4) * 4]);
        Assert.AreEqual((byte)0, pixels[(4 * 8 + 4) * 4 + 3]);
        Assert.AreEqual((byte)0, pixels[(1 * 8 + 5) * 4 + 3]);
    }

    [TestMethod]
    public void OverlappingArtworkKeepsUnderlyingOwnerAtTransparentPixels()
    {
        var pixels = new byte[6 * 4];
        var owners = new int[6];
        var viewport = new Rectangle(0, 0, 5, 1);
        var lower = new byte[] { 70, 50, 30, 200 };
        var upper = new byte[] { 0, 0, 0, 0, 20, 10, 5, 100 };

        Assert.IsTrue(DockArtworkBlend.Render(pixels, 6, new Rectangle(1, 0, 3, 1),
            viewport, default, 0, lower, 1, 1, 1, owners: owners, owner: 1));
        Assert.IsTrue(DockArtworkBlend.Render(pixels, 6, new Rectangle(2, 0, 4, 1),
            viewport, default, 0, upper, 2, 1, 1, owners: owners, owner: 2));

        int[] expected = [0, 1, 1, 2, 2, 0];
        CollectionAssert.AreEqual(expected, owners);
    }

    [TestMethod]
    public void WholeArtworkHasNoGlassSeamAndMovesByFractionsOfAPixel()
    {
        var pixels = new byte[8 * 8 * 4];
        var icon = new byte[] { 70, 50, 30, 200 };
        var viewport = new Rectangle(0, 0, 8, 8);
        var glass = new Rectangle(0, 4, 8, 4);
        Assert.IsTrue(DockArtworkBlend.Render(pixels, 8, new RectangleF(1.25f, 1, 4, 6),
            viewport, glass, 0, icon, 1, 1, 1, paintInsideGlass: true));

        Assert.AreEqual((byte)200, pixels[(3 * 8 + 2) * 4 + 3]);
        Assert.AreEqual((byte)200, pixels[(4 * 8 + 2) * 4 + 3]);
        Assert.AreEqual((byte)150, pixels[(4 * 8 + 1) * 4 + 3]);
        Assert.AreEqual((byte)50, pixels[(4 * 8 + 5) * 4 + 3]);
        Assert.AreEqual((byte)0, pixels[(4 * 8 + 6) * 4 + 3]);
    }
}
