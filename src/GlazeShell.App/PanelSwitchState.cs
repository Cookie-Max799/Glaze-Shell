using GlazeShell.Windows.WindowManagement;

namespace GlazeShell.App;

internal sealed class PanelSwitchState
{
    internal const int CloseMilliseconds = 280;
    private const int FocusSettleMilliseconds = 1200;
    private long _closingAt;
    private bool _leftHotZone;
    private nint? _settledForeground;

    internal bool Pending { get; private set; }
    internal bool Closing => _closingAt != 0;

    internal void Begin() => Pending = true;

    internal void End(bool dismiss)
    {
        Pending = false;
        if (dismiss)
        {
            _closingAt = Environment.TickCount64;
            _leftHotZone = false;
            _settledForeground = null;
        }
    }

    internal void Allow()
    {
        Pending = false;
        _closingAt = 0;
    }

    internal bool ShouldStayHidden(bool overHotZone, bool autoHide)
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

        if (!autoHide)
        {
            Allow();
            return false;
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

}
