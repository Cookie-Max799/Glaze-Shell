using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.App;

internal sealed class PanelSwitchState
{
    internal const int CloseMilliseconds = 280;
    private const int FocusSettleMilliseconds = 1200;
    private long _closingAt;
    private double _initialReveal;
    private bool _leftHotZone;
    private nint? _settledForeground;

    internal bool Pending { get; private set; }
    internal bool Closing => _closingAt != 0;

    internal void Begin() => Pending = true;

    internal void End(bool dismiss, double reveal)
    {
        Pending = false;
        if (dismiss)
        {
            _closingAt = Environment.TickCount64;
            _initialReveal = reveal;
            _leftHotZone = false;
            _settledForeground = null;
        }
    }

    internal void Allow()
    {
        Pending = false;
        _closingAt = 0;
    }

    internal bool ShouldStayHidden(bool overHotZone)
    {
        if (!Closing)
        {
            return false;
        }

        var elapsed = Environment.TickCount64 - _closingAt;
        if (elapsed < CloseMilliseconds)
        {
            _leftHotZone = !overHotZone;
            return true;
        }

        _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out _);
        if (elapsed >= FocusSettleMilliseconds && foreground != 0)
        {
            if (_settledForeground is { } previous && foreground != previous)
            {
                Allow();
                return false;
            }
            _settledForeground = foreground;
        }

        if (overHotZone && _leftHotZone)
        {
            Allow();
            return false;
        }

        _leftHotZone |= !overHotZone;
        return true;
    }

    internal double ClosingReveal =>
        _initialReveal * (1 + Math.Cos(Math.PI *
            Math.Clamp((Environment.TickCount64 - _closingAt) / (double)CloseMilliseconds, 0, 1))) / 2;
}
