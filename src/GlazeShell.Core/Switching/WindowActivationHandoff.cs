namespace GlazeShell.Core.Switching;

/// <summary>Allows a bounded focus handoff only while the original focus context is still present.</summary>
public static class WindowActivationHandoff
{
    public static bool CanClaimForeground(nint active, nint source, nint overview) =>
        active == 0 || active == source || active == overview;

    public static bool CanRecoverForeground(nint active, nint source, nint overview, uint? inputStamp, uint? currentInput) =>
        inputStamp is not null && inputStamp == currentInput && CanClaimForeground(active, source, overview);
}
