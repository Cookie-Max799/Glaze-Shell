using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace GlazeShell.Windows.WindowManagement;

internal static class NativeDropCaption
{
    private const int StructBytes = 4 + 2 * 260 * sizeof(char);
    private const int NoImage = 8;
    private const int InvalidImage = -1;
    private static readonly uint Format = RegisterClipboardFormatW("DropDescription");

    internal static bool TrySet(IDataObject data, bool suppress)
    {
        if (Format == 0) return false;
        var memory = GlobalAlloc(0x42, StructBytes);
        if (memory == 0) return false;
        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == 0) return false;
            try
            {
                var bytes = new byte[StructBytes];
                BinaryPrimitives.WriteInt32LittleEndian(bytes, suppress ? NoImage : InvalidImage);
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
            }
            finally { _ = GlobalUnlock(memory); }

            var format = new FORMATETC
            {
                cfFormat = unchecked((short)Format),
                tymed = TYMED.TYMED_HGLOBAL,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
            };
            var medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = memory };
            data.SetData(ref format, ref medium, release: true);
            memory = 0;
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: native drop caption not supported. {exception.GetType().Name}");
            return false;
        }
        finally
        {
            if (memory != 0) _ = GlobalFree(memory);
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string format);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalFree(nint memory);
}
