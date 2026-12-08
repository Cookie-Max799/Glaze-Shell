using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace GlazeShell.Windows.Applications;

internal static class NativeIconFrame
{
    private static readonly nint GroupIcon = 14;
    private static readonly nint Icon = 3;

    internal static nint Read(string path, int index, int preferredSize)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || index == int.MinValue)
            return 0;

        var extension = Path.GetExtension(path).ToUpperInvariant();
        if (extension == ".ICO") return index == 0 ? ReadIconFile(path, preferredSize) : 0;
        if (extension is not (".EXE" or ".DLL")) return 0;
        var module = LoadLibraryEx(path, 0, 0x22);
        if (module == 0) return 0;
        try
        {
            nint group = 0;
            if (index < 0 && -index <= ushort.MaxValue)
                group = FindResource(module, -index, GroupIcon);
            else if (index >= 0)
            {
                var current = 0;
                _ = EnumResourceNames(module, GroupIcon, (handle, type, name, _) =>
                {
                    if (current++ != index) return true;
                    group = FindResource(handle, name, type);
                    return false;
                }, 0);
            }

            var directory = ReadResource(module, group, 6 + 14 * 1024);
            var choice = Select(directory, preferredSize);
            if (choice is not { } frame) return 0;
            var raw = ReadResource(module, FindResource(module, frame.Id, Icon), 2 * 1024 * 1024);
            return raw.Length == 0 ? 0 : CreateIconFromResourceEx(raw, (uint)raw.Length, true, 0x00030000,
                frame.Width, frame.Height, 0);
        }
        finally
        {
            _ = FreeLibrary(module);
        }
    }

    private static nint ReadIconFile(string path, int preferredSize)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[6];
            stream.ReadExactly(header);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            if (count is < 1 or > 1024) return 0;
            var entries = new byte[count * 16];
            stream.ReadExactly(entries);
            var group = new byte[6 + count * 14];
            header.CopyTo(group);
            for (var index = 0; index < count; index++)
            {
                var place = group.AsSpan(6 + index * 14, 14);
                entries.AsSpan(index * 16, 12).CopyTo(place);
                BinaryPrimitives.WriteUInt16LittleEndian(place[12..], (ushort)(index + 1));
            }
            if (Select(group, preferredSize) is not { } frame) return 0;
            var entry = entries.AsSpan((frame.Id - 1) * 16, 16);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]);
            if (length is 0 or > 2 * 1024 * 1024 || offset < 6 + entries.Length || (long)offset + length > stream.Length)
                return 0;

            stream.Position = offset;
            var raw = new byte[(int)length];
            stream.ReadExactly(raw);
            return CreateIconFromResourceEx(raw, length, true, 0x00030000, frame.Width, frame.Height, 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static byte[] ReadResource(nint module, nint resource, int maxSize)
    {
        if (resource == 0) return [];
        var length = SizeofResource(module, resource);
        if (length == 0 || length > maxSize) return [];
        var data = LockResource(LoadResource(module, resource));
        if (data == 0) return [];
        var result = new byte[(int)length];
        Marshal.Copy(data, result, 0, result.Length);
        return result;
    }

    internal static (int Id, int Width, int Height)? Select(ReadOnlySpan<byte> directory, int preferredSize)
    {
        if (preferredSize <= 0 || directory.Length < 6 ||
            BinaryPrimitives.ReadUInt16LittleEndian(directory) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(directory[2..]) != 1) return null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(directory[4..]);
        if (count < 1 || count > (directory.Length - 6) / 14) return null;

        var best = int.MaxValue;
        (int Id, int Width, int Height)? choice = null;
        for (var index = 0; index < count; index++)
        {
            var entry = directory.Slice(6 + index * 14, 14);
            var width = entry[0] == 0 ? 256 : entry[0];
            var height = entry[1] == 0 ? 256 : entry[1];
            var edge = Math.Max(width, height);
            var bits = Math.Min(32, (int)BinaryPrimitives.ReadUInt16LittleEndian(entry[6..]));
            var id = BinaryPrimitives.ReadUInt16LittleEndian(entry[12..]);
            if (id == 0) continue;
            var sizeRank = edge >= preferredSize ? edge - preferredSize : 256 + preferredSize - edge;
            var rank = sizeRank * 64 + 32 - bits;
            if (rank >= best) continue;
            best = rank;
            choice = (id, width, height);
        }
        return choice;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool ResourceCallback(nint module, nint type, nint name, nint parameter);

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint LoadLibraryEx(string path, nint file, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(nint module);
    [DllImport("kernel32.dll", EntryPoint = "EnumResourceNamesW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNames(nint module, nint type, ResourceCallback callback, nint parameter);
    [DllImport("kernel32.dll", EntryPoint = "FindResourceW", ExactSpelling = true)]
    private static extern nint FindResource(nint module, nint name, nint type);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SizeofResource(nint module, nint resource);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LoadResource(nint module, nint resource);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LockResource(nint handle);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CreateIconFromResourceEx(byte[] data, uint length,
        [MarshalAs(UnmanagedType.Bool)] bool icon, uint version, int width, int height, uint flags);
}
