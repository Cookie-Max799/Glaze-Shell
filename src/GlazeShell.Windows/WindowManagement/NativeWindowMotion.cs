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

        // Never queue SW_HIDE for an opening window. SW_SHOWNOACTIVATE
        // restores the existing iconic window without relying on a two-message
        // hide/show handoff. Preserve the saved maximize state where applicable.
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        var maximize = User32.GetWindowPlacement(hwnd, ref placement) &&
            (placement.Flags & User32.WpfRestoreToMaximized) != 0;
        nativeAnimationMayPlay = maximize && MinimizeAndRestoreEnabled();
        return window.Exists && User32.ShowWindowAsync(hwnd, maximize ? User32.SwMaximize : 4);
    }

    public static bool IsDockRestoreComplete(PreviewWindowIdentity window) =>
        window.Exists && DesktopThumbnail.CanUseLiveSource(window.Handle) &&
        ApplicationActivationService.IsForeground(new GlazeShell.Core.Switching.SwitchableWindow(
            (long)window.Handle, string.Empty, false, ProcessId: unchecked((int)window.ProcessId)));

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
        var target = new GlazeShell.Core.Switching.SwitchableWindow(
            (long)hwnd, string.Empty, false, ProcessId: unchecked((int)window.ProcessId));
        if (IsDockRestoreComplete(window)) return true;
        return stillOurClick() && ApplicationActivationService.Activate(target, restoreMinimized: false, retry: true) &&
            IsDockRestoreComplete(window);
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
