namespace GlazeShell.Core.Display;

public sealed class DockActivationGate
{
    private const long LaunchGraceMilliseconds = 900;
    private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, long> _launchedAt = new(StringComparer.OrdinalIgnoreCase);

    public bool TryBegin(string applicationId, long now)
    {
        foreach (var (id, started) in _launchedAt)
        {
            if (now - started is < 0 or >= LaunchGraceMilliseconds)
                _launchedAt.Remove(id);
        }

        return _active.Add(applicationId);
    }

    public bool CanLaunch(string applicationId, long now) =>
        !_launchedAt.TryGetValue(applicationId, out var started) ||
        now - started is < 0 or >= LaunchGraceMilliseconds;

    public void Complete(string applicationId, bool launched, long now)
    {
        if (!_active.Remove(applicationId)) return;
        if (launched) _launchedAt[applicationId] = now;
    }
}
