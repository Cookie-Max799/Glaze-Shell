using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public sealed class SwitcherExcludedWindow : IDisposable
{
    private const string ExclusionProperty = "GlazeShell.SwitcherExcluded";
    private const nuint SubclassId = 0x474C5A53;
    private static readonly SubclassProc Callback = OnMessage;
    private nint _window;

    private SwitcherExcludedWindow(nint window) => _window = window;

    public static SwitcherExcludedWindow? TryAttach(nint window)
    {
        if (window == 0 || !User32.IsWindow(window) || !User32.SetPropW(window, ExclusionProperty, 1)) return null;
        if (!SetWindowSubclass(window, Callback, SubclassId, 0))
        {
            _ = User32.RemovePropW(window, ExclusionProperty);
            return null;
        }

        OverlayWindow.EnsureToolWindowIsHiddenFromSwitchers(window);
        return new SwitcherExcludedWindow(window);
    }

    public static bool IsExcluded(nint window)
    {
        for (var depth = 0; window != 0 && depth < 16; depth++)
        {
            if (User32.GetPropW(window, ExclusionProperty) != 0) return true;
            window = User32.GetWindow(window, User32.GwOwner);
        }
        return false;
    }

    public void Dispose()
    {
        if (_window == 0) return;
        _ = RemoveWindowSubclass(_window, Callback, SubclassId);
        _ = User32.RemovePropW(_window, ExclusionProperty);
        _window = 0;
    }

    private static nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == 0x007C && unchecked((int)wParam) == User32.GwlExStyle && lParam != 0)
        {
            var result = DefSubclassProc(hwnd, message, wParam, lParam);
            var nextStyle = unchecked((uint)Marshal.ReadInt32(lParam, sizeof(uint)));
            var hiddenStyle = (nextStyle & ~(uint)User32.WsExAppWindow) | (uint)User32.WsExToolWindow;
            Marshal.WriteInt32(lParam, sizeof(uint), unchecked((int)hiddenStyle));
            return result;
        }
        if (message == 0x0082)
        {
            _ = RemoveWindowSubclass(hwnd, Callback, SubclassId);
            _ = User32.RemovePropW(hwnd, ExclusionProperty);
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);
}
