namespace GlazeShell.Windows.Shell;

internal enum TaskViewKeyAction { Pass, Consume, Trigger }

/// <summary>Pairs consumed Tab presses and releases independently of Windows key release order.</summary>
internal sealed class TaskViewKeyRouting
{
    private bool _claimedTab;
    private bool _tabDown;

    internal TaskViewKeyAction OnTab(bool down, bool enabled, bool windowsHeld, bool extraModifier)
    {
        if (!down)
        {
            var action = _claimedTab ? TaskViewKeyAction.Consume : TaskViewKeyAction.Pass;
            _tabDown = _claimedTab = false;
            return action;
        }

        if (_tabDown) return _claimedTab ? TaskViewKeyAction.Consume : TaskViewKeyAction.Pass;
        _tabDown = true;
        if (!enabled || !windowsHeld || extraModifier) return TaskViewKeyAction.Pass;

        _claimedTab = true;
        return TaskViewKeyAction.Trigger;
    }
}
