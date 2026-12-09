using System.Globalization;

namespace GlazeShell.Core.Discovery;

public sealed record ApplicationLaunchResult
{
    private ApplicationLaunchResult(bool started, int? processId, string? error, bool requestedMinimized = false)
    {
        Started = started;
        ProcessId = processId;
        Error = error;
        RequestedMinimized = requestedMinimized;
    }

    public bool Started { get; }

    public int? ProcessId { get; }

    public string? Error { get; }

    public bool RequestedMinimized { get; }

    public static ApplicationLaunchResult Success(int? processId, bool requestedMinimized = false) =>
        new(true, processId, null, requestedMinimized);

    public static ApplicationLaunchResult Failure(string error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        return new(false, null, error);
    }

    public override string ToString() =>
        Started
            ? string.Create(CultureInfo.InvariantCulture, $"Started (pid {ProcessId?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})")
            : string.Create(CultureInfo.InvariantCulture, $"Failed: {Error}");
}
