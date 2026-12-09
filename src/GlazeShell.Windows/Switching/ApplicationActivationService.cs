using GlazeShell.Core.Switching;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Switching;

/// <summary>
/// Действия переключателя приложений над чужими окнами: активация, сворачивание,
/// закрытие и циклический переход по окнам одного приложения (Alt+`).
/// </summary>
/// <remarks>
/// Активация идёт через <see cref="OverlayWindow.ActivateForInput"/>: панель переключателя
/// показана без активации, и обычный <c>SetForegroundWindow</c> из фонового процесса
/// система отклоняет. Если окно принадлежит приложению с повышенными правами, фокус
/// может не передаться — метод честно возвращает <see langword="false"/>, чтобы
/// вызывающий не считал переключение состоявшимся.
/// </remarks>
public static class ApplicationActivationService
{
    public static uint? ReadInputStamp() => User32.ReadLastInputStamp();

    public static bool Activate(SwitchableWindow window, bool restoreMinimized, bool retry = false, bool useShellFallback = false)
    {
        var hwnd = (nint)window.Handle;
        if (!IsOriginalWindow(window) || User32.IsHungAppWindow(hwnd))
        {
            return false;
        }

        var minimized = User32.IsIconic(hwnd);
        if (minimized && !restoreMinimized)
        {
            _ = User32.SetForegroundWindow(hwnd);
            minimized = User32.IsIconic(hwnd);
        }

        if (minimized) _ = User32.ShowWindowAsync(hwnd, User32.SwRestore);

        if (!User32.IsWindowEnabled(hwnd))
        {
            var popup = User32.GetWindow(hwnd, User32.GwEnabledPopup);
            if (popup != 0 && User32.IsWindowVisible(popup) && User32.IsWindowEnabled(popup))
            {
                hwnd = popup;
            }
        }

        if (!IsForeground(window))
        {
            _ = User32.SetForegroundWindow(hwnd);
        }

        if (!IsForeground(window))
        {
            _ = OverlayWindow.ActivateForInput(hwnd, attachTarget: retry, focusTarget: false);
        }

        if (!IsForeground(window))
        {
            // Retry after detaching; do not invoke the legacy native Alt+Tab path.
            _ = User32.SetForegroundWindow(hwnd);
        }

        if (useShellFallback && !IsForeground(window) && IsOriginalWindow(window))
        {
            User32.SwitchToThisWindow(hwnd, true);
        }

        // Do not surface an unactivated window briefly while Windows still owns the handoff.
        if (retry && IsForeground(window) && !User32.IsIconic(hwnd) && !User32.IsHungAppWindow(hwnd))
        {
            _ = User32.SetWindowPos(hwnd, User32.HwndTop, 0, 0, 0, 0,
                User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoActivate | User32.SwpShowWindow);
        }

        return IsForeground(window);
    }

    public static void CloseKeyboardMenu(nint foreground)
    {
        if (foreground == 0 || User32.GetForegroundWindow() != foreground)
        {
            return;
        }

        var info = new User32.GuiThreadInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<User32.GuiThreadInfo>(),
        };
        if (User32.GetGUIThreadInfo(0, ref info) && (info.Flags & User32.GuiMenuFlags) != 0)
        {
            var owner = info.MenuOwner != 0 ? info.MenuOwner : foreground;
            _ = User32.SendMessageTimeoutW(owner, User32.WmCancelMode, 0, string.Empty,
                User32.SmtoAbortIfHung, 30, out _);
        }
    }

    public static bool IsForeground(SwitchableWindow window)
    {
        var target = (nint)window.Handle;
        var active = User32.GetForegroundWindow();
        if (active == 0 || !IsOriginalWindow(window) || User32.IsIconic(target))
        {
            return false;
        }

        for (var depth = 0; active != 0 && depth < 8; depth++)
        {
            if (active == target)
            {
                return true;
            }

            active = User32.GetWindow(active, User32.GwOwner);
        }

        return false;
    }

    private static bool IsOriginalWindow(SwitchableWindow window)
    {
        var handle = (nint)window.Handle;
        return User32.IsWindow(handle) && User32.GetWindowThreadProcessId(handle, out var ownerProcessId) != 0 &&
            (window.ProcessId == 0 || ownerProcessId == window.ProcessId);
    }

    public static bool Minimize(SwitchableWindow window)
    {
        var hwnd = (nint)window.Handle;
        if (!User32.IsWindow(hwnd) || User32.IsIconic(hwnd))
        {
            return false;
        }

        _ = User32.ShowWindow(hwnd, User32.SwMinimize);
        return User32.IsIconic(hwnd);
    }

    public static void Restore(SwitchableWindow window)
    {
        var hwnd = (nint)window.Handle;
        if (User32.IsWindow(hwnd) && User32.IsIconic(hwnd))
        {
            _ = User32.ShowWindow(hwnd, User32.SwShowNoActivate);
        }
    }

    public static bool Close(SwitchableWindow window)
    {
        var hwnd = (nint)window.Handle;
        return User32.GetWindowThreadProcessId(hwnd, out var processId) != 0 &&
            (window.ProcessId == 0 || processId == (uint)window.ProcessId) &&
            User32.PostMessage(hwnd, User32.WmClose, 0, 0);
    }

    /// <summary>
    /// Переключает окна приложения, которому принадлежит активное окно (Alt+`).
    /// Окна берутся в порядке Z-порядка; переход циклический.
    /// </summary>
    /// <returns><see langword="true"/>, если фокус перешёл к другому окну.</returns>
    public static bool CycleForegroundWindow()
    {
        var foreground = User32.GetForegroundWindow();

        if (foreground == 0)
        {
            return false;
        }

        var windows = SwitchableApplicationProvider.GetGroupWindows(foreground);

        if (windows.Count < 2)
        {
            return false;
        }

        var index = -1;

        for (var i = 0; i < windows.Count; i++)
        {
            if ((nint)windows[i].Handle == foreground)
            {
                index = i;
                break;
            }
        }

        var target = windows[(index + 1) % windows.Count];
        var hwnd = (nint)target.Handle;

        if (hwnd == 0 || !User32.IsWindow(hwnd))
        {
            return false;
        }

        if (User32.IsIconic(hwnd))
        {
            _ = User32.ShowWindow(hwnd, User32.SwRestore);
        }

        return OverlayWindow.ActivateForInput(hwnd);
    }
}
