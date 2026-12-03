using System.Runtime.InteropServices;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public static class PanelOcclusion
{
    private const int RefreshMilliseconds = 100;

    [ThreadStatic]
    private static List<PixelRect>? _windows;

    [ThreadStatic]
    private static long _refreshAt;

    public static bool IntersectsWindow(PixelRect panel)
    {
        if (panel.Width <= 0 || panel.Height <= 0)
        {
            return false;
        }

        var now = Environment.TickCount64;
        var windows = _windows ??= [];
        if (now >= _refreshAt)
        {
            windows.Clear();
            _ = User32.EnumWindows((hwnd, parameter) =>
            {
                var style = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
                if (!User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
                    (style & (nint)(User32.WsExToolWindow | User32.WsExNoActivate)) != 0 ||
                    OverlayWindow.IsDesktopLayer(hwnd) ||
                    (Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                {
                    return true;
                }

                _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
                if (ShellForeground.IsDesktopOrShellUi(hwnd, processId))
                {
                    return true;
                }

                if (Dwmapi.DwmGetWindowFrame(hwnd, Dwmapi.DwmwaExtendedFrameBounds, out var frame, Marshal.SizeOf<Rect>()) == 0 &&
                    frame.Right > frame.Left && frame.Bottom > frame.Top)
                {
                    windows.Add(new PixelRect(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top));
                }
                else if (OverlayWindow.TryGetWindowBounds(hwnd, out var bounds))
                {
                    windows.Add(bounds);
                }

                return true;
            }, 0);
            _refreshAt = now + RefreshMilliseconds;
        }

        foreach (var window in windows)
        {
            if (panel.X < window.X + window.Width && window.X < panel.X + panel.Width &&
                panel.Y < window.Y + window.Height && window.Y < panel.Y + panel.Height)
            {
                return true;
            }
        }

        return false;
    }
}
