using System.Runtime.InteropServices;
using System.Text;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Shell;

public static class ShellContextMenu
{
    private const uint FirstCommand = 1;
    private const uint LastCommand = 0x7FFF;
    private const uint ExtendedVerbs = 0x100;
    private const uint CanRename = 0x10;
    private const uint Unicode = 0x4000;
    private const uint VerbUnicode = 4;
    private const nuint SubclassId = 0x47534D;
    private static readonly Guid ItemHandler = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private static readonly Guid FolderBackgroundHandler = new("3981E226-F559-11D3-8E3A-00C04F6837D5");
    private static readonly Guid ContextMenuId = typeof(IContextMenu).GUID;

    public static bool Show(nint owner, string parsingName, bool folderBackground = false) =>
        owner != 0 && WithMenu(parsingName, folderBackground, (menu, handle, count) =>
        {
            _ = User32.GetCursorPos(out var position);
            var messages = menu as IContextMenu3;
            var legacyMessages = messages is null ? menu as IContextMenu2 : null;
            var subclass = (SubclassProcedure)ForwardMessage;
            var installed = (messages is not null || legacyMessages is not null) &&
                SetWindowSubclass(owner, subclass, SubclassId, 0);
            int command;
            try
            {
                _ = User32.SetForegroundWindow(owner);
                command = User32.TrackPopupMenuEx(handle, User32.TpmReturnCmd | User32.TpmRightButton,
                    position.X, position.Y, owner, 0);
                _ = User32.PostMessage(owner, User32.WmNull, 0, 0);
            }
            finally
            {
                if (installed) _ = RemoveWindowSubclass(owner, subclass, SubclassId);
            }
            return command == 0 || Invoke(menu, owner, (uint)command - FirstCommand);

            nint ForwardMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
            {
                if (message is 0x0117 or 0x002B or 0x002C or 0x0120)
                {
                    if (messages?.HandleMenuMsg2(message, wParam, lParam, out var result) == 0) return result;
                    if (message != 0x0120 && legacyMessages?.HandleMenuMsg(message, wParam, lParam) == 0) return 0;
                }
                return DefSubclassProc(hwnd, message, wParam, lParam);
            }
        });

    public static bool TryInvoke(nint owner, string parsingName, params string[] verbs) =>
        owner != 0 && WithMenu(parsingName, false, (menu, _, count) =>
        {
            var buffer = new StringBuilder(128);
            for (uint offset = 0; offset < count; offset++)
            {
                buffer.Clear();
                if (menu.GetCommandString(offset, VerbUnicode, 0, buffer, (uint)buffer.Capacity) == 0 &&
                    verbs.Contains(buffer.ToString(), StringComparer.OrdinalIgnoreCase))
                {
                    return Invoke(menu, owner, offset);
                }
            }
            return false;
        });

    internal static bool WithMenu(string name, bool background, Func<IContextMenu, nint, uint, bool> action)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        nint itemPointer = 0;
        nint contextPointer = 0;
        nint handle = 0;
        IShellItem? item = null;
        IContextMenu? menu = null;
        try
        {
            if (Shell32.SHCreateItemFromParsingName(name, 0, in ShellIdentifiers.InterfaceIShellItem, out itemPointer) < 0 ||
                itemPointer == 0) return false;
            item = (IShellItem)Marshal.GetObjectForIUnknown(itemPointer);
            var handler = background ? FolderBackgroundHandler : ItemHandler;
            if (item.BindToHandler(0, in handler, in ContextMenuId, out contextPointer) < 0 || contextPointer == 0) return false;

            menu = (IContextMenu)Marshal.GetObjectForIUnknown(contextPointer);
            handle = User32.CreatePopupMenu();
            if (handle == 0) return false;
            var result = menu.QueryContextMenu(handle, 0, FirstCommand, LastCommand, ExtendedVerbs | CanRename);
            var count = (uint)result & 0xFFFF;
            return result >= 0 && count != 0 && action(menu, handle, count);
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            if (handle != 0) _ = User32.DestroyMenu(handle);
            if (menu is not null) Marshal.ReleaseComObject(menu);
            if (contextPointer != 0) Marshal.Release(contextPointer);
            if (item is not null) Marshal.ReleaseComObject(item);
            if (itemPointer != 0) Marshal.Release(itemPointer);
        }
    }

    private static bool Invoke(IContextMenu menu, nint owner, uint offset)
    {
        var invocation = new InvokeCommandInfo
        {
            Size = (uint)Marshal.SizeOf<InvokeCommandInfo>(),
            Mask = Unicode,
            Owner = owner,
            Verb = (nint)offset,
            VerbWide = (nint)offset,
            Show = 1,
        };
        return menu.InvokeCommand(in invocation) >= 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct InvokeCommandInfo
    {
        internal uint Size;
        internal uint Mask;
        internal nint Owner;
        internal nint Verb;
        internal nint Parameters;
        internal nint Directory;
        internal int Show;
        internal uint Hotkey;
        internal nint Icon;
        internal nint Title;
        internal nint VerbWide;
        internal nint ParametersWide;
        internal nint DirectoryWide;
        internal nint TitleWide;
        internal Point InvocationPoint;
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] int InvokeCommand(in InvokeCommandInfo command);
        [PreserveSig] int GetCommandString(nuint offset, uint flags, nint reserved,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder buffer, uint capacity);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2 : IContextMenu
    {
        [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] new int InvokeCommand(in InvokeCommandInfo command);
        [PreserveSig] new int GetCommandString(nuint offset, uint flags, nint reserved,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder buffer, uint capacity);
        [PreserveSig] int HandleMenuMsg(uint message, nuint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3 : IContextMenu2
    {
        [PreserveSig] new int QueryContextMenu(nint menu, uint index, uint firstId, uint lastId, uint flags);
        [PreserveSig] new int InvokeCommand(in InvokeCommandInfo command);
        [PreserveSig] new int GetCommandString(nuint offset, uint flags, nint reserved,
            [MarshalAs(UnmanagedType.LPWStr)] StringBuilder buffer, uint capacity);
        [PreserveSig] new int HandleMenuMsg(uint message, nuint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, nuint wParam, nint lParam, out nint result);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProcedure(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProcedure procedure, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProcedure procedure, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
