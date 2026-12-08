using GlazeShell.Core.Models;

namespace GlazeShell.Core.Display;

/// <summary>Arms a dock tile only after a deliberate hold and at most once per drag.</summary>
public sealed class DockFileHover
{
    internal const int DwellMilliseconds = 420;
    private readonly HashSet<string> _activated = new(StringComparer.Ordinal);
    private string? _candidate;
    private long _enteredAt;

    public bool Observe(string? key, long now)
    {
        if (!string.Equals(_candidate, key, StringComparison.Ordinal))
        {
            _candidate = key;
            _enteredAt = now;
            return false;
        }

        return key is not null && now - _enteredAt >= DwellMilliseconds && _activated.Add(key);
    }

    /// <summary>A chooser abandoned without picking a window may be reopened.</summary>
    public void Rearm(string key)
    {
        _activated.Remove(key);
        if (_candidate == key) _candidate = null;
    }

    public static bool MatchesWindow(IEnumerable<WindowInfo> windows, WindowInfo chosen) =>
        windows.Any(window => window.Id == chosen.Id && window.ProcessId == chosen.ProcessId);

    public void Reset()
    {
        _activated.Clear();
        _candidate = null;
    }
}
