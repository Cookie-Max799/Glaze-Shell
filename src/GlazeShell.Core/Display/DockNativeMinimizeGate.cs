namespace GlazeShell.Core.Display;

public sealed class DockNativeMinimizeGate
{
    private const int DockRequestLifetimeMs = 400;
    private readonly HashSet<(string Id, int ProcessId, uint At)> _recent = [];
    private (string Id, int ProcessId, uint At)? _dockRequest;

    public void MarkDockRequest(string id, int processId, uint now) =>
        _dockRequest = (id, processId, now);

    public bool TryAccept(string id, int processId, uint eventTime, uint now)
    {
        if (MillisecondsRemaining(eventTime, now) <= 0) return false;
        _recent.RemoveWhere(ticket => MillisecondsRemaining(ticket.At, now) <= 0);
        if (!_recent.Add((id, processId, eventTime))) return false;

        if (_dockRequest is { } own && own.Id == id && own.ProcessId == processId &&
            unchecked(eventTime - own.At) <= DockRequestLifetimeMs)
        {
            _dockRequest = null;
            return false;
        }
        return true;
    }

    public static int MillisecondsRemaining(uint eventTime, uint now)
    {
        var age = unchecked(now - eventTime);
        return age >= DockGenieHandoff.MaximumNativeMinimizeStartAgeMs
            ? 0
            : DockGenieHandoff.MaximumNativeMinimizeStartAgeMs - (int)age;
    }
}
