using System.Runtime.InteropServices;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Switching;

internal static class DesktopSwitchIndicator
{
    private const string HostClass = "XamlExplorerHostIslandWindow";
    private const string BridgeClass = "Windows.UI.Composition.DesktopWindowContentBridge";
    private const string BridgeName = "DesktopWindowXamlSource";
    private const long VisibleStyle = 0x10000000;
    private static readonly Lock Gate = new();
    private static readonly TimeSpan DisplayTime = TimeSpan.FromMilliseconds(2750);
    private static (nint Host, nint Bridge, uint ProcessId) _hidden;
    private static int _version;

    static DesktopSwitchIndicator()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreImmediately();
    }

    internal static int Hide()
    {
        lock (Gate)
        {
            if (_hidden.Bridge == 0)
            {
                var taskbar = User32.FindWindow("Shell_TrayWnd", null);
                if (taskbar == 0 || User32.GetWindowThreadProcessId(taskbar, out var explorer) == 0)
                {
                    return 0;
                }

                var candidate = FindBridge(explorer);
                if (candidate.Bridge == 0 ||
                    (User32.GetWindowLongPtr(candidate.Bridge, User32.GwlStyle) & VisibleStyle) == 0 ||
                    !SetVisible(candidate.Bridge, false))
                {
                    return 0;
                }

                _hidden = (candidate.Host, candidate.Bridge, explorer);
            }

            return ++_version;
        }
    }

    internal static void Release(int lease, bool switched)
    {
        if (lease != 0)
        {
            _ = RestoreAfterSwitchAsync(lease, switched);
        }
    }

    private static async Task RestoreAfterSwitchAsync(int lease, bool switched)
    {
        if (switched)
        {
            await Task.Delay(DisplayTime).ConfigureAwait(false);
        }

        lock (Gate)
        {
            if (_version == lease)
            {
                Restore();
            }
        }
    }

    private static void RestoreImmediately()
    {
        lock (Gate)
        {
            Restore();
        }
    }

    private static void Restore()
    {
        var (host, bridge, processId) = _hidden;
        _hidden = default;
        if (bridge != 0 && User32.GetWindowThreadProcessId(host, out var actual) != 0 && actual == processId &&
            User32.FindWindowEx(host, 0, BridgeClass, BridgeName) == bridge)
        {
            _ = SetVisible(bridge, true);
        }
    }

    private static (nint Host, nint Bridge) FindBridge(uint explorer)
    {
        (nint Host, nint Bridge) result = default;
        for (nint host = 0; (host = User32.FindWindowEx(0, host, HostClass, string.Empty)) != 0;)
        {
            if (User32.GetWindowThreadProcessId(host, out var processId) == 0 ||
                processId != explorer || !IsCompactHost(host))
            {
                continue;
            }

            var bridge = User32.FindWindowEx(host, 0, BridgeClass, BridgeName);
            if (bridge == 0)
            {
                continue;
            }

            if (result.Bridge != 0)
            {
                return default;
            }

            result = (host, bridge);
        }

        return result;
    }

    private static bool IsCompactHost(nint host)
    {
        var monitor = User32.MonitorFromWindow(host, User32.MonitorDefaultToNearest);
        var display = new MonitorInfoEx { Size = (uint)Marshal.SizeOf<MonitorInfoEx>() };
        if (!User32.GetMonitorInfoW(monitor, ref display) || !User32.GetWindowRect(host, out var bounds))
        {
            return false;
        }

        // Explorer also owns full-screen XAML islands with the same class and child.
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        return width > 0 && height > 0 &&
            width < (display.Monitor.Right - display.Monitor.Left) / 2 &&
            height < (display.Monitor.Bottom - display.Monitor.Top) / 4;
    }

    private static bool SetVisible(nint window, bool visible)
    {
        var flags = User32.SwpNoMove | User32.SwpNoSize | User32.SwpNoZOrder |
            User32.SwpNoActivate | User32.SwpAsyncWindowPos;
        flags |= visible ? User32.SwpShowWindow : User32.SwpHideWindow;
        return User32.SetWindowPos(window, 0, 0, 0, 0, 0, flags);
    }
}
