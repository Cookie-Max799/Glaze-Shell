namespace GlazeShell.Core.Display;

/// <summary>Separates dock input, window handoff and settled foreground from hover.</summary>
public sealed class DockTransitionVisibility
{
    public const int HandoffSettleMilliseconds = 180;
    public const int OcclusionSettleMilliseconds = 115;

    private int _active;
    private long _settleAt;
    private bool _landingPending;
    private nint _tuckedAgainst;
    private nint _coveringWindow;
    private bool _coveredTuck;
    private bool? _stableOcclusion;
    private bool _candidateOcclusion;
    private long _candidateAt;

    public void Begin() => _active++;

    public void End(long now)
    {
        if (_active == 0) return;
        if (--_active == 0) Settle(now);
    }

    public void Settle(long now)
    {
        _landingPending = true;
        _settleAt = now + HandoffSettleMilliseconds;
    }

    public bool IsHolding(long now, bool windowAnimating) =>
        _active > 0 || windowAnimating || (_landingPending && now < _settleAt);

    public void RevealExplicitly()
    {
        _landingPending = false;
        _tuckedAgainst = 0;
        _coveredTuck = false;
    }

    // A landed fullscreen frame wins over the settling delay. Remember that frame so
    // deliberate later edge reveals while the same app is active do not re-tuck it.
    public bool ObserveCoveringWindow(nint foreground, bool coversMonitor)
    {
        if (foreground == 0) return false;
        var next = coversMonitor ? foreground : 0;
        if (next == _coveringWindow) return false;
        if (_coveredTuck && _tuckedAgainst == _coveringWindow)
            _tuckedAgainst = 0;
        _coveringWindow = next;
        _coveredTuck = next != 0;
        if (!_coveredTuck) return false;
        _landingPending = false;
        _tuckedAgainst = next;
        return true;
    }

    public bool ShouldTuck(long now, bool windowAnimating, nint foreground, bool application, out bool justTucked)
    {
        justTucked = false;
        if (_landingPending && !IsHolding(now, windowAnimating))
        {
            _landingPending = false;
            var landed = application ? foreground : 0;
            justTucked = landed != 0 && landed != _tuckedAgainst;
            if (landed != _tuckedAgainst) _coveredTuck = false;
            _tuckedAgainst = landed;
        }
        else if (foreground != 0 && (_tuckedAgainst != foreground || !application))
        {
            _tuckedAgainst = 0;
        }

        return application && foreground != 0 && _tuckedAgainst == foreground;
    }

    public bool ObserveOcclusion(bool occupied, long now, bool immediate)
    {
        if (immediate || _stableOcclusion is null)
        {
            _candidateOcclusion = occupied;
            _candidateAt = now;
            _stableOcclusion = occupied;
        }
        else if (_candidateOcclusion != occupied)
        {
            _candidateOcclusion = occupied;
            _candidateAt = now;
        }
        else if (now - _candidateAt >= OcclusionSettleMilliseconds)
        {
            _stableOcclusion = occupied;
        }

        return _stableOcclusion.Value;
    }
}
