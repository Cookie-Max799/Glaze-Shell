using GlazeShell.Core.Models;

namespace GlazeShell.Core.Display;

public static class DockActivationTarget
{
    public static WindowInfo? Resolve(IReadOnlyList<WindowInfo> windows, string? cachedWindowId,
        string? liveForegroundId = null)
    {
        ArgumentNullException.ThrowIfNull(windows);
        WindowInfo? cached = null;
        WindowInfo? visible = null;

        foreach (var window in windows)
        {
            var active = liveForegroundId is null ? window.IsForeground :
                string.Equals(window.Id, liveForegroundId, StringComparison.Ordinal);
            if (active && window.State != WindowState.Minimized) return window;
            if (string.Equals(window.Id, cachedWindowId, StringComparison.Ordinal)) cached = window;
            if (window.State != WindowState.Minimized) visible ??= window;
        }

        return cached ?? visible ?? (windows.Count == 0 ? null : windows[0]);
    }

    // A raw foreground notification may change during native restore. Only
    // abandon the user's click when fresh input also leaves us at another window.
    public static bool MayContinue(string? origin, string? foreground, string target, bool sameInput) =>
        sameInput || foreground is null || foreground == origin || foreground == target;
}
