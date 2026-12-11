using System.Runtime.InteropServices;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public static class PanelOcclusion
{
    private const int RefreshMilliseconds = 100;

    [ThreadStatic]
    private static List<(nint Window, PixelRect Bounds)>? _windows;

    [ThreadStatic]
    private static long _refreshAt;

    // The active drag is sampled by its controller, not by the cached enumeration.
    public static bool IntersectsWindow(PixelRect panel, nint movingWindow = 0, PixelRect? liveBounds = null)
    {
        if (panel.Width <= 0 || panel.Height <= 0) return false;

        var now = Environment.TickCount64;
        var windows = _windows ??= [];
        if (now >= _refreshAt)
        {
            windows.Clear();
            _ = User32.EnumWindows((hwnd, _) =>
            {
                if (TryGetOccludingWindowBounds(hwnd, out var bounds))
                    windows.Add((hwnd, bounds));
                return true;
            }, 0);
            _refreshAt = now + RefreshMilliseconds;
        }

        return IntersectsCurrent(panel, windows, movingWindow, liveBounds);
    }

    internal static bool IntersectsCurrent(PixelRect panel,
        List<(nint Window, PixelRect Bounds)> windows, nint movingWindow, PixelRect? liveBounds)
    {
        if (movingWindow != 0 && liveBounds is { } current && Intersects(panel, current)) return true;

        foreach (var (window, bounds) in windows)
        {
            if (window != movingWindow && Intersects(panel, bounds)) return true;
        }

        return false;
    }

    public static void RefreshOnNextCheck() => _refreshAt = 0;

    public static bool IntersectsWindow(nint hwnd, PixelRect panel) =>
        hwnd != 0 && panel.Width > 0 && panel.Height > 0 &&
        TryGetOccludingWindowBounds(hwnd, out var bounds) && Intersects(panel, bounds);

    private static bool Intersects(PixelRect panel, PixelRect window) =>
        panel.X < window.X + window.Width && window.X < panel.X + panel.Width &&
        panel.Y < window.Y + window.Height && window.Y < panel.Y + panel.Height;

    public static bool TryGetOccludingWindowBounds(nint hwnd, out PixelRect bounds)
    {
        bounds = default;
        var style = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        if (!User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
            (style & (nint)(User32.WsExToolWindow | User32.WsExNoActivate)) != 0 ||
            OverlayWindow.IsDesktopLayer(hwnd) || SwitcherExcludedWindow.IsExcluded(hwnd) ||
            (Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            return false;

        _ = User32.GetWindowThreadProcessId(hwnd, out var processId);
        return !ShellForeground.IsDesktopOrShellUi(hwnd, processId) && TryGetVisibleFrame(hwnd, out bounds);
    }

    internal static bool TryGetVisibleFrame(nint hwnd, out PixelRect bounds)
    {
        if (Dwmapi.DwmGetWindowFrame(hwnd, Dwmapi.DwmwaExtendedFrameBounds, out var frame, Marshal.SizeOf<Rect>()) != 0 ||
            frame.Right <= frame.Left || frame.Bottom <= frame.Top)
            return OverlayWindow.TryGetWindowBounds(hwnd, out bounds);

        bounds = new PixelRect(frame.Left, frame.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
        return true;
    }
}
