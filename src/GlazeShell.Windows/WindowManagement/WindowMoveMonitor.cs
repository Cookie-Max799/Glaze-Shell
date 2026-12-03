using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public sealed class WindowMoveMonitor : IDisposable
{
    private const uint MoveStart = 0x000A;
    private const uint MoveEnd = 0x000B;
    private readonly WinEventProc _callback;
    private readonly Action<nint, bool> _onMove;
    private nint _hook;

    public WindowMoveMonitor(Action<nint, bool> onMove)
    {
        _onMove = onMove;
        _callback = OnEvent;
        _hook = User32.SetWinEventHook(MoveStart, MoveEnd, 0, _callback, 0, 0, 0);
    }

    private void OnEvent(nint hook, uint type, nint hwnd, uint objectId, uint childId, uint threadId, uint time)
    {
        if (hwnd != 0 && objectId == 0 && childId == 0) _onMove(hwnd, type == MoveStart);
    }

    public static bool TryGetScreen(nint hwnd, out PixelRect screen)
    {
        screen = default;
        if (User32.IsZoomed(hwnd) || OverlayWindow.IsToolWindow(hwnd)) return false;
        var monitor = User32.MonitorFromWindow(hwnd, User32.MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
        if (monitor == 0 || !User32.GetMonitorInfoW(monitor, ref info)) return false;
        var rect = info.Monitor;
        screen = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return true;
    }

    public static bool TryGetWindowArrangement(out bool enabled)
    {
        uint value = 0;
        var result = User32.SystemParametersInfoW(0x0082, 0, ref value, 0);
        enabled = value != 0;
        return result;
    }

    public static bool SetWindowArrangement(bool enabled) =>
        SystemParametersInfoW(0x0083, 0, enabled ? 1 : 0, 0);

    public static bool TryGetWorkArea(nint hwnd, out PixelRect work)
    {
        work = default;
        var monitor = User32.MonitorFromWindow(hwnd, User32.MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
        if (monitor == 0 || !User32.GetMonitorInfoW(monitor, ref info)) return false;
        var rect = info.WorkArea;
        work = new PixelRect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return true;
    }

    public static void Place(nint hwnd, PixelRect bounds) =>
        _ = User32.SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height,
            User32.SwpNoZOrder | User32.SwpNoActivate);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint param, nint value, uint flags);

    public void Dispose()
    {
        if (_hook == 0) return;
        _ = User32.UnhookWinEvent(_hook);
        _hook = 0;
    }
}
