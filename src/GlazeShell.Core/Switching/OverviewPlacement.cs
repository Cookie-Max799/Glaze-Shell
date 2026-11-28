namespace GlazeShell.Core.Switching;

public sealed record OverviewPlacement(
    string MonitorId,
    long WindowHandle,
    int ProcessId,
    double X,
    double Y,
    double Width,
    double Height);
