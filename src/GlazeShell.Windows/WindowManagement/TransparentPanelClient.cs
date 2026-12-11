using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public sealed class TransparentPanelClient : IDisposable
{
    private const nuint SubclassId = 0x474C5A47;
    private static readonly SubclassProc Callback = OnMessage;
    private nint _window;

    private TransparentPanelClient(nint window) => _window = window;

    public static TransparentPanelClient? TryAttach(nint window)
    {
        if (!SetWindowSubclass(window, Callback, SubclassId, 0)) return null;
        if (!OverlayWindow.SetTransparentClient(window, true))
        {
            _ = RemoveWindowSubclass(window, Callback, SubclassId);
            return null;
        }

        var dc = Gdi32.GetDC(window);
        if (dc != 0)
        {
            try { ClearClient(window, dc); }
            finally { _ = Gdi32.ReleaseDC(window, dc); }
        }
        return new TransparentPanelClient(window);
    }

    public bool Refresh() => _window != 0 && OverlayWindow.SetTransparentClient(_window, true);

    public void Dispose()
    {
        if (_window == 0) return;
        _ = RemoveWindowSubclass(_window, Callback, SubclassId);
        _ = OverlayWindow.SetTransparentClient(_window, false);
        _window = 0;
    }

    private static nint OnMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        switch (message)
        {
            case 0x0014 when ClearClient(hwnd, (nint)wParam):
                return 1;
            case 0x031E:
                _ = OverlayWindow.SetTransparentClient(hwnd, true);
                break;
            case 0x0082:
                _ = RemoveWindowSubclass(hwnd, Callback, SubclassId);
                break;
        }
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private static bool ClearClient(nint window, nint dc) =>
        dc != 0 && User32.GetClientRect(window, out var rect) && FillRect(dc, ref rect, GetStockObject(4)) != 0;

    private delegate nint SubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint GetStockObject(int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int FillRect(nint dc, ref Rect rect, nint brush);
}
