using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public static class MaximizeButtonHitTest
{
    private const uint NonClientHitTest = 0x0084;
    private const int HitMaximizeButton = 9;
    private const uint RootAncestor = 2;
    private const nint MaximizeBox = 0x00010000;

    public static nint ForegroundWindow => User32.GetForegroundWindow();
    public static bool IsMaximized(nint window) => User32.IsZoomed(window);
    public static bool IsEscapeDown => User32.GetAsyncKeyState(0x1B) < 0;

    public static bool IsOverButton(nint window, int x, int y)
    {
        if (window == 0 || !User32.IsWindowVisible(window) || OverlayWindow.IsToolWindow(window) ||
            (User32.GetWindowLongPtr(window, User32.GwlStyle) & MaximizeBox) == 0 ||
            !User32.GetWindowRect(window, out var rect) || x < rect.Left || x >= rect.Right ||
            y < rect.Top || y >= Math.Min(rect.Bottom, rect.Top + 96 * OverlayWindow.GetScaleFactor(window)))
            return false;

        var underCursor = WindowFromPoint(new Point { X = x, Y = y });
        if (underCursor != window && GetAncestor(underCursor, RootAncestor) != window)
            return false;

        var position = unchecked((nint)(int)(((uint)y & 0xFFFF) << 16 | ((uint)x & 0xFFFF)));
        return SendMessageTimeout(window, NonClientHitTest, 0, position, User32.SmtoAbortIfHung, 25, out var hit) != 0 &&
            hit == HitMaximizeButton;
    }

    public static bool TryPlace(nint window, int layout)
    {
        if (window == 0 || window != ForegroundWindow || layout is < -1 or > 1)
            return false;

        if (layout == 0) return User32.ShowWindowAsync(window, User32.SwMaximize);
        var monitor = User32.MonitorFromWindow(window, User32.MonitorDefaultToNearest);
        var info = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        if (monitor == 0 || !User32.GetMonitorInfoW(monitor, ref info) || !User32.GetWindowPlacement(window, ref placement))
            return false;

        var bounds = GetHalf(new PixelRect(info.Monitor.Left, info.Monitor.Top,
            info.WorkArea.Right - info.WorkArea.Left, info.WorkArea.Bottom - info.WorkArea.Top), layout);
        placement.Flags = 4;
        placement.ShowCommand = 1;
        placement.NormalPosition = new Rect
        {
            Left = bounds.X, Top = bounds.Y, Right = bounds.X + bounds.Width, Bottom = bounds.Y + bounds.Height,
        };
        return SetWindowPlacement(window, ref placement);
    }

    internal static PixelRect GetHalf(PixelRect work, int layout)
    {
        var half = work.Width / 2;
        return layout < 0 ? work with { Width = half } :
            new PixelRect(work.X + half, work.Y, work.Width - half, work.Height);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint WindowFromPoint(Point point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(nint window, ref WindowPlacement placement);
}
