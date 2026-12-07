namespace GlazeShell.Core.Switching;

public sealed record SwitchableWindow(
    long Handle,
    string Title,
    bool IsMinimized,
    string? ExecutablePath = null,
    double PreviewAspectRatio = 1.6,
    int ProcessId = 0)
{
    public int RecentActivationCount { get; init; }
}
