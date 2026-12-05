namespace GlazeShell.Core.Display;

/// <summary>
/// Tracks the latest user intent separately from a panel's visual presence while its animation finishes.
/// Asynchronous preparation and animation callbacks can commit only against their own version.
/// </summary>
public sealed class AnchoredPanelState
{
    private long _version;

    public bool WantsOpen { get; private set; }

    public long? BeginOpen()
    {
        if (WantsOpen) return null;
        WantsOpen = true;
        return ++_version;
    }

    public long? BeginClose()
    {
        if (!WantsOpen) return null;
        WantsOpen = false;
        return ++_version;
    }

    public bool IsCurrent(long version) => _version == version;
}
