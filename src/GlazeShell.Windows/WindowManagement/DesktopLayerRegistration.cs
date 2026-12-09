using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public sealed class DesktopLayerRegistration : IDisposable
{
    private const uint MouseActivate = 0x0021;
    private const int MouseNoActivate = 3;
    private const uint SystemColorChanged = 0x0015;
    private const uint ThemeChanged = 0x031A;
    private readonly nint _window;
    private readonly Action _appearanceChanged;
    private readonly Action? _inputCanceled;
    private readonly SubclassProcedure _procedure;
    private bool _installed;

    public DesktopLayerRegistration(nint window, Action appearanceChanged, Action? inputCanceled = null)
    {
        _window = window;
        _appearanceChanged = appearanceChanged;
        _inputCanceled = inputCanceled;
        _procedure = ProcessMessage;
        _installed = SetWindowSubclass(window, _procedure, 1, 0);
        OverlayWindow.MakeDesktopLevelToolWindow(window);
    }

    private nint ProcessMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        // Return MA_NOACTIVATE, not MA_NOACTIVATEANDEAT: desktop icons, the
        // marquee, context menus and drag still receive their pointer events.
        // This is also needed when Windows uses active-window mouse tracking.
        if (message == MouseActivate) return MouseNoActivate;

        if (message == User32.WmCancelMode) _inputCanceled?.Invoke();

        if (message is User32.WmSettingChange or SystemColorChanged or ThemeChanged)
        {
            _appearanceChanged();
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_installed) _ = RemoveWindowSubclass(_window, _procedure, 1);
        _installed = false;
        OverlayWindow.UnmarkDesktopLayer(_window);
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
