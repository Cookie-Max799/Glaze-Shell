using GlazeShell.Windows.Applications;

namespace GlazeShell.Windows.Tests.Applications;

[TestClass]
public sealed class ShellIconProviderTests
{
    [TestMethod]
    public void InternetShortcutLoadsItsDeclaredIcon()
    {
        var directory = Directory.CreateTempSubdirectory("glaze-url-icon-");
        var shortcut = Path.Combine(directory.FullName, "Sample.url");
        var resource = Path.Combine(Environment.SystemDirectory, "shell32.dll");
        try
        {
            File.WriteAllText(shortcut, $"[InternetShortcut]\r\nURL=https://example.com/\r\nIconFile={resource}\r\nIconIndex=3\r\n");
            var actual = ShellIconProvider.TryReadInternetShortcutIcon(shortcut, 48);
            var expected = ShellIconProvider.TryReadResourceIcon(resource, 3, 48);

            Assert.IsNotNull(actual);
            Assert.IsNotNull(expected);
            CollectionAssert.AreEqual(expected.Bgra, actual.Bgra);
        }
        finally
        {
            File.Delete(shortcut);
            directory.Delete();
        }
    }

    [TestMethod]
    public async Task ExplicitIcoSelectsItsNativeFrameForTheRequestedSize()
    {
        var directory = Directory.CreateTempSubdirectory("glaze-resource-icon-");
        try
        {
            var path = Path.Combine(directory.FullName, "multi-frame.ico");
            using (var stream = File.Create(path))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)2);
                var offset = 6 + 2 * 16;
                offset += WriteDirectoryEntry(writer, 16, offset);
                _ = WriteDirectoryEntry(writer, 64, offset);
                WriteFrame(writer, 16, 20);
                WriteFrame(writer, 64, 230);
            }

            // The frames use distinct colours so merely upscaling 16px cannot pass.
            var identity = new DockIconIdentity(null, null, path, 0, null, null);
            var high = await DockIconResolver.TryResolveAsync(identity, null, 64);
            Assert.IsNotNull(high);
            Assert.AreEqual(64, high.Width);
            Assert.AreEqual(64, high.Height);
            Assert.AreEqual((byte)230, high.Bgra[0]);
            var low = ShellIconProvider.TryReadResourceIcon(path, 0, 16);
            Assert.IsNotNull(low);
            Assert.AreEqual(16, low.Width);
            Assert.AreEqual((byte)20, low.Bgra[0]);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static int WriteDirectoryEntry(BinaryWriter writer, byte size, int offset)
    {
        var length = 40 + size * size * 4 + MaskStride(size) * size;
        writer.Write(size);
        writer.Write(size);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(length);
        writer.Write(offset);
        return length;
    }

    private static void WriteFrame(BinaryWriter writer, int size, byte blue)
    {
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2); // XOR colour plane and AND mask share a DIB header.
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(new byte[24]);
        for (var index = 0; index < size * size; index++)
        {
            writer.Write(blue);
            writer.Write((byte)0);
            writer.Write((byte)0);
            writer.Write(byte.MaxValue);
        }
        writer.Write(new byte[MaskStride(size) * size]);
    }

    private static int MaskStride(int size) => (size + 31) / 32 * 4;

    [TestMethod]
    public void TryGetIconReturnsNullForMissingPath()
    {
        Assert.IsNull(ShellIconProvider.TryGetIcon(null));
        Assert.IsNull(ShellIconProvider.TryGetIcon("   "));
        Assert.IsNull(ShellIconProvider.TryGetIcon(
            Path.Combine(Path.GetTempPath(), $"glaze-missing-{Guid.NewGuid():N}", "child.bin")));
        Assert.IsNull(ShellIconProvider.TryGetIcon(Path.GetTempPath(), size: 0));
    }

    [TestMethod]
    public void TryGetIconReturnsPixelsForFileAndFolder()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"glaze-icons-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);

        try
        {
            var file = Path.Combine(directory, "sample.txt");
            File.WriteAllText(file, "x");

            var folderPixels = ShellIconProvider.TryGetIcon(directory, size: 48);
            var filePixels = ShellIconProvider.TryGetIcon(file, size: 48);

            Assert.IsNotNull(folderPixels);
            Assert.IsNotNull(filePixels);

            if (folderPixels is null || filePixels is null)
            {
                return;
            }

            Assert.AreNotEqual(0, folderPixels.Width);
            Assert.AreNotEqual(0, folderPixels.Height);
            Assert.HasCount(folderPixels.Width * folderPixels.Height * 4, folderPixels.Bgra);
            Assert.IsNotEmpty(filePixels.Bgra);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
