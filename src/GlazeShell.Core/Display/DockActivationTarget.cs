using GlazeShell.Core.Models;

namespace GlazeShell.Core.Display;

public static class DockActivationTarget
{
    public static WindowInfo? Resolve(IReadOnlyList<WindowInfo> windows, string? cachedWindowId)
    {
        ArgumentNullException.ThrowIfNull(windows);
        WindowInfo? cached = null;
        WindowInfo? visible = null;

        foreach (var window in windows)
        {
            if (window.IsForeground && window.State != WindowState.Minimized) return window;
            if (string.Equals(window.Id, cachedWindowId, StringComparison.Ordinal)) cached = window;
            if (window.State != WindowState.Minimized) visible ??= window;
        }

        return cached ?? visible ?? (windows.Count == 0 ? null : windows[0]);
    }
}
