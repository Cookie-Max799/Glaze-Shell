using System.Runtime.InteropServices;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

public static class NativeWindowMotion
{
    public static bool MinimizeAndRestoreEnabled()
    {
        var info = new AnimationInfo { Size = (uint)Marshal.SizeOf<AnimationInfo>() };
        const uint getAnimation = 0x0048;
        return !SystemParametersInfoW(getAnimation, info.Size, ref info, 0) || info.Minimize != 0;
    }

    public static bool TryQueueDockMinimize(PreviewWindowIdentity window)
    {
        var hwnd = window.Handle;
        if (!window.Exists || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
            User32.IsHungAppWindow(hwnd) || !User32.ShowWindowAsync(hwnd, User32.SwHide)) return false;

        const int showMinimizedWithoutActivation = 7;
        if (window.Exists && User32.ShowWindowAsync(hwnd, showMinimizedWithoutActivation)) return true;

        const int showCurrentPlacementWithoutActivation = 8;
        if (window.Exists) _ = User32.ShowWindowAsync(hwnd, showCurrentPlacementWithoutActivation);
        return false;
    }

    public static bool TryQueueDockRestore(PreviewWindowIdentity window, out bool nativeAnimationMayPlay)
    {
        nativeAnimationMayPlay = false;
        var hwnd = window.Handle;
        if (!window.Exists || !User32.IsIconic(hwnd) || User32.IsHungAppWindow(hwnd)) return false;

        // A visible iconic HWND gets the Windows taskbar flyout even under the
        // opaque Genie frame, outside the restored bounds. Queue hide + restore
        // to the same window thread while it is still iconic. No visible window
        // is hidden, the native saved placement remains in force, and we never
        // change desktop-wide animation settings or a foreign window's styles.
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        var show = User32.GetWindowPlacement(hwnd, ref placement) &&
            (placement.Flags & User32.WpfRestoreToMaximized) != 0 ? User32.SwMaximize : User32.SwRestore;
        var desktopAnimations = MinimizeAndRestoreEnabled();
        var hiddenForRestore = desktopAnimations && User32.IsWindowVisible(hwnd) &&
            window.Exists && User32.ShowWindowAsync(hwnd, User32.SwHide);
        nativeAnimationMayPlay = desktopAnimations && !hiddenForRestore;
        if (!window.Exists) return false;
        if (User32.ShowWindowAsync(hwnd, show)) return true;

        // A failed post did not enqueue a restore. If the hide was queued, make
        // one best-effort recovery before allowing the caller's normal fallback.
        return hiddenForRestore && window.Exists && User32.ShowWindowAsync(hwnd, show);
    }

    public static uint? ReadInputTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }

    /// <summary>Activate the exact already-restored window without issuing another show/restore.</summary>
    public static bool FocusRestoredWindow(PreviewWindowIdentity window, Func<bool> stillOurClick)
    {
        var hwnd = window.Handle;
        if (!window.Exists || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
            User32.IsHungAppWindow(hwnd) || !stillOurClick()) return false;
        if (User32.GetForegroundWindow() == hwnd || User32.SetForegroundWindow(hwnd)) return true;
        return window.Exists && stillOurClick() && OverlayWindow.ActivateForInput(hwnd, focusTarget: false);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);
    public static PreviewWindowIdentity FindNewLaunchWindow(uint processId)
    {
        if (processId == 0) return default;
        PreviewWindowIdentity result = default;
        User32.EnumWindows((hwnd, _) =>
        {
            var identity = PreviewWindowIdentity.Read(hwnd);
            const int caption = 0x00C00000;
            const int appWindow = 0x00040000;
            var style = User32.GetWindowLongPtr(hwnd, User32.GwlStyle);
            var extended = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
            if (identity.ProcessId != processId || User32.GetWindow(hwnd, User32.GwOwner) != 0 ||
                ((style & caption) != caption && (extended & appWindow) == 0) ||
                (extended & User32.WsExToolWindow) != 0 ||
                (!DesktopThumbnail.IsMinimizedSource(hwnd) && !DesktopThumbnail.CanUseLiveSource(hwnd))) return true;
            result = identity;
            return false;
        }, 0);
        return result;
    }

    public static bool ShowLaunchWindow(PreviewWindowIdentity window, bool activate) =>
        window.Exists && DesktopThumbnail.IsMinimizedSource(window.Handle) &&
        User32.ShowWindowAsync(window.Handle, activate ? User32.SwRestore : 4 /* SW_SHOWNOACTIVATE */);

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimationInfo
    {
        public uint Size;
        public int Minimize;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref AnimationInfo value, uint flags);
}
