using System.Buffers.Binary;
using GlazeShell.Windows.Applications;

namespace GlazeShell.Windows.Tests;

[TestClass]
public sealed class NativeIconFrameTests
{
    [TestMethod]
    public void PrefersActualLargerFrameAndFullColorOverUpscaling()
    {
        var entries = Directory((32, 32, 32, 1), (64, 64, 8, 2), (64, 64, 32, 3), (0, 0, 32, 4));
        Assert.AreEqual((3, 64, 64), NativeIconFrame.Select(entries, 50));
        Assert.AreEqual((4, 256, 256), NativeIconFrame.Select(entries, 96));
        Assert.AreEqual((1, 32, 32), NativeIconFrame.Select(entries, 24));
    }

    [TestMethod]
    public void LowResolutionOnlyKeepsItsActualSizeAndRejectsTruncation()
    {
        var entries = Directory((16, 16, 8, 2), (32, 32, 32, 3));
        Assert.AreEqual((3, 32, 32), NativeIconFrame.Select(entries, 96));
        Assert.IsNull(NativeIconFrame.Select(entries.AsSpan(0, entries.Length - 1), 96));
    }

    private static byte[] Directory(params (byte Width, byte Height, ushort Bits, ushort Id)[] sizes)
    {
        var data = new byte[6 + sizes.Length * 14];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)sizes.Length);
        for (var index = 0; index < sizes.Length; index++)
        {
            var (width, height, bits, id) = sizes[index];
            var place = data.AsSpan(6 + index * 14, 14);
            place[0] = width;
            place[1] = height;
            BinaryPrimitives.WriteUInt16LittleEndian(place[6..], bits);
            BinaryPrimitives.WriteUInt16LittleEndian(place[12..], id);
        }
        return data;
    }
}
