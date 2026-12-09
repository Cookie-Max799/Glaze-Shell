using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;
using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.Windows.Shell;

/// <summary>
/// Действия оболочки Windows, доступные с верхней панели: свернуть все окна и открыть
/// список виртуальных рабочих столов.
/// </summary>
/// <remarks>
/// Обе операции выполняет сама Windows: приложение только просит оболочку. Это дешевле
/// и надёжнее, чем воспроизводить поведение через перебор окон.
/// </remarks>
public static class DesktopActions
{
    /// <summary>
    /// Команда «Показать рабочий стол» панели задач. Значение 419 — штатная команда
    /// <c>Shell_TrayWnd</c>, которую Windows использует для того же действия.
    /// </summary>
    private const int ShowDesktopCommand = 419;

    /// <summary>Идентификатор виртуальных рабочих столов в оболочке Windows.</summary>
    private const string TaskViewTarget = "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}";

    /// <summary>Сворачивает все окна и показывает рабочий стол.</summary>
    public static bool ShowDesktop()
    {
        var taskbar = User32.FindWindow("Shell_TrayWnd", null);

        return taskbar != 0 &&
               User32.PostMessage(taskbar, User32.WmCommand, ShowDesktopCommand, 0);
    }

    /// <summary>
    /// Minimizes only the ordinary application sampled at pointer-down. This never
    /// restores a minimized window or executes the toggle-all Shell command.
    /// </summary>
    public static bool TryMinimizeForegroundApplication(nint expectedWindow, uint expectedProcess)
    {
        if (!OverlayWindow.TryGetForegroundWindow(out var foreground, out var process) ||
            foreground != expectedWindow || process != expectedProcess ||
            !CanMinimizeApplicationWindow(foreground, process))
            return false;

        return User32.ShowWindowAsync(foreground, User32.SwMinimize);
    }

    internal static bool CanMinimizeApplicationWindow(nint hwnd, uint process)
    {
        if (hwnd == 0 || process == 0 || !User32.IsWindowVisible(hwnd) || User32.IsIconic(hwnd) ||
            OverlayWindow.IsDesktopLayer(hwnd) || OverlayWindow.IsGlazeToolWindow(hwnd) ||
            User32.GetWindow(hwnd, User32.GwOwner) != 0)
            return false;

        const long minimizeBox = 0x00020000L;
        const long child = 0x40000000L;
        const long disabled = 0x08000000L;
        var style = User32.GetWindowLongPtr(hwnd, User32.GwlStyle);
        var exStyle = User32.GetWindowLongPtr(hwnd, User32.GwlExStyle);
        return (style & (minimizeBox | child | disabled)) == minimizeBox &&
            (exStyle & (User32.WsExToolWindow | User32.WsExNoActivate)) == 0 &&
            User32.GetWindowClassName(hwnd) is not ("" or "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    public static bool ToggleDesktop()
    {
        object? shell = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return ShowDesktop();
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return ShowDesktop();
            }

            shellType.InvokeMember("ToggleDesktop", System.Reflection.BindingFlags.InvokeMethod, null, shell, null,
                CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Desktop: toggling the desktop failed. {exception}");
            return ShowDesktop();
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
            {
                _ = Marshal.ReleaseComObject(shell);
            }
        }
    }

    /// <summary>Открывает представление задач (виртуальные рабочие столы Windows).</summary>
    public static bool ShowTaskView()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = FileExplorer.ExecutablePath,
                Arguments = TaskViewTarget,
                UseShellExecute = true,
            });

            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return false;
        }
    }
}
