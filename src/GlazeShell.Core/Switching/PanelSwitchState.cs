namespace GlazeShell.Core.Switching;

public sealed class PanelSwitchState(Func<long>? ticks = null)
{
    public const int CloseMilliseconds = 280;
    private const int OcclusionSettleMilliseconds = 120;
    private const int StableDesktopMilliseconds = 250;
    private const int MaxDesktopSampleGapMilliseconds = 180;
    private const int ActivationTimeoutMilliseconds = 3000;
    private readonly Func<long> _ticks = ticks ?? (() => Environment.TickCount64);
    private readonly PanelEdgeReveal _edge = new();
    private long? _closingAt;
    private long? _activatedAt;
    private bool _activationPending;
    private long? _desktopSince;
    private long _lastDesktopSampleAt;
    private nint _desktopForeground;

    public bool Pending { get; private set; }
    public bool Closing => _closingAt.HasValue;

    public void Begin()
    {
        Allow();
        Pending = true;
    }

    public void End(bool dismiss, bool? pointerAtEdge = true)
    {
        Allow();
        if (!dismiss) return;

        _closingAt = _ticks();
        _activationPending = true;
        _edge.Reset(pointerAtEdge);
    }

    public void FinishActivation(bool succeeded)
    {
        if (!_activationPending) return;

        _activationPending = false;
        _activatedAt = succeeded ? _ticks() : null;
    }

    public void Allow()
    {
        Pending = false;
        _closingAt = null;
        _activatedAt = null;
        _activationPending = false;
        _desktopSince = null;
    }

    public bool TryAllowWindowMove()
    {
        if (_closingAt is { } closingAt)
        {
            var now = _ticks();
            if (now - closingAt < CloseMilliseconds || IsActivationSettling(now, closingAt)) return false;
        }

        Allow();
        return true;
    }

    public bool ShouldStayHidden(bool? overHotZone, nint desktopForeground)
    {
        if (_closingAt is not { } closingAt) return false;

        var now = _ticks();
        var elapsed = now - closingAt;
        var edgeReveal = _edge.Observe(overHotZone);
        var activationSettling = IsActivationSettling(now, closingAt);

        var stableDesktop = ObserveDesktop(now, activationSettling ? 0 : desktopForeground);
        if (elapsed < CloseMilliseconds || activationSettling || (!edgeReveal && !stableDesktop)) return true;

        Allow();
        return false;
    }

    private bool IsActivationSettling(long now, long closingAt) =>
        (_activationPending && now - closingAt < ActivationTimeoutMilliseconds) ||
        (_activatedAt is { } activatedAt && now - activatedAt < OcclusionSettleMilliseconds);

    private bool ObserveDesktop(long now, nint foreground)
    {
        if (foreground == 0)
        {
            _desktopSince = null;
            return false;
        }

        if (_desktopSince is null || _desktopForeground != foreground ||
            now - _lastDesktopSampleAt > MaxDesktopSampleGapMilliseconds)
        {
            _desktopSince = now;
            _desktopForeground = foreground;
        }

        _lastDesktopSampleAt = now;
        return now - _desktopSince.Value >= StableDesktopMilliseconds;
    }
}
