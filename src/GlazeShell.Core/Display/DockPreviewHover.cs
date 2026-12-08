namespace GlazeShell.Core.Display;

/// <summary>Delays previews per tile and grants a short bridge to the preview window.</summary>
public sealed class DockPreviewHover
{
    private const int DwellMs = 440;
    private const int LeaveMs = 165;
    private string? _candidate;
    private string? _shown;
    private long _enteredAt;
    private long _lastInsideAt;

    public string? Observe(string? tile, bool overPopup, long now)
    {
        if (overPopup && _shown is not null)
        {
            _candidate = _shown;
            _lastInsideAt = now;
            return _shown;
        }

        if (tile != _candidate)
        {
            _candidate = tile;
            _enteredAt = now;
        }

        if (tile is not null && tile == _shown)
        {
            _lastInsideAt = now;
            return _shown;
        }

        if (tile is not null && now - _enteredAt >= DwellMs)
        {
            _shown = tile;
            _lastInsideAt = now;
        }
        else if (_shown is not null && now - _lastInsideAt >= LeaveMs)
        {
            _shown = null;
        }

        return _shown;
    }

    public void Reset() => _candidate = _shown = null;
}
