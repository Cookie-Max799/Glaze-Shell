namespace GlazeShell.Core.Display;

public sealed class DockActivationGate
{
    private const long LaunchGraceMilliseconds = 900;
    private readonly HashSet<string> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long At, long Grace)> _launchedAt = new(StringComparer.OrdinalIgnoreCase);

    public bool TryBegin(string applicationId, long now)
    {
        foreach (var (id, launch) in _launchedAt)
        {
            if (LaunchGraceExpired(now, launch))
                _launchedAt.Remove(id);
        }

        return _active.Add(applicationId);
    }

    public bool CanLaunch(string applicationId, long now) =>
        !_launchedAt.TryGetValue(applicationId, out var launch) || LaunchGraceExpired(now, launch);

    public void Complete(string applicationId, bool launched, long now, long launchGraceMilliseconds = LaunchGraceMilliseconds)
    {
        if (!_active.Remove(applicationId)) return;
        if (launched) _launchedAt[applicationId] = (now, launchGraceMilliseconds);
    }

    private static bool LaunchGraceExpired(long now, (long At, long Grace) launch)
    {
        var elapsed = now - launch.At;
        return elapsed < 0 || elapsed >= launch.Grace;
    }
}
