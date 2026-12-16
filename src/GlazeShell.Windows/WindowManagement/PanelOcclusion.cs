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

        return IntersectsCurrent(panel, CurrentWindows(), movingWindow, liveBounds);
    }

    private static List<(nint Window, PixelRect Bounds)> CurrentWindows()
    {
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
            windows.Sort(static (a, b) => a.Bounds.X.CompareTo(b.Bounds.X));
            _refreshAt = now + RefreshMilliseconds;
        }

        return windows;
    }

    public static PixelRect VisibleBottomSpan(PixelRect panel, nint movingWindow = 0,
        PixelRect? liveBounds = null, bool preferRight = false) =>
        UncoveredSpan(panel, CurrentWindows(), movingWindow, liveBounds, preferRight);

    internal static PixelRect UncoveredSpan(PixelRect panel, List<(nint Window, PixelRect Bounds)> ordered,
        nint movingWindow, PixelRect? liveBounds, bool preferRight)
    {
        if (panel.Width <= 0 || panel.Height <= 0) return default;
        var useLive = movingWindow != 0 && liveBounds is { } moving && Intersects(panel, moving);
        var blocker = liveBounds.GetValueOrDefault();
        var end = panel.X + panel.Width;
        var current = panel.X;
        PixelRect best = default;
        foreach (var (window, bounds) in ordered)
        {
            if (window == movingWindow || !Intersects(panel, bounds)) continue;
            KeepFree(current, Math.Min(end, bounds.X));
            current = Math.Max(current, bounds.X + bounds.Width);
            if (current >= end) break;
        }
        KeepFree(current, end);
        return best;

        void KeepFree(int from, int to)
        {
            if (!useLive || blocker.X >= to || blocker.X + blocker.Width <= from)
            {
                Keep(from, to);
                return;
            }
            Keep(from, blocker.X);
            Keep(blocker.X + blocker.Width, to);
        }

        void Keep(int from, int to)
        {
            var width = to - from;
            if (width > best.Width || (width > 0 && width == best.Width && preferRight))
                best = new PixelRect(from, panel.Y, width, panel.Height);
        }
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

    public static bool ForegroundFillsWorkArea(nint foreground, PixelRect work, int tolerance)
    {
        if (foreground == 0 || work.Width <= 0 || work.Height <= 0) return false;
        foreach (var (window, frame) in CurrentWindows())
        {
            if (window == foreground) return CoversWorkArea(frame, work, tolerance);
        }
        return false;
    }

    internal static bool CoversWorkArea(PixelRect frame, PixelRect work, int tolerance) =>
        frame.X <= work.X + tolerance && frame.Y <= work.Y + tolerance &&
        frame.X + frame.Width >= work.X + work.Width - tolerance &&
        frame.Y + frame.Height >= work.Y + work.Height - tolerance;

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
