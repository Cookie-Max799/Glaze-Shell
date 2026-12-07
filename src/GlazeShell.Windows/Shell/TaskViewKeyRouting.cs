namespace GlazeShell.Windows.Shell;

internal enum TaskViewKeyAction { Pass, Consume, Toggle, SelectNext, SelectPrevious }

/// <summary>Pairs consumed Tab presses and releases independently of Windows key release order.</summary>
internal sealed class TaskViewKeyRouting
{
    private bool _claimedTab;
    private bool _tabDown;

    internal TaskViewKeyAction OnTab(bool down, bool windowsHeld, bool windowsUsedForTaskView,
        bool overviewFocused, bool ctrlOrAlt, bool shift)
    {
        if (!down)
        {
            var released = _claimedTab ? TaskViewKeyAction.Consume : TaskViewKeyAction.Pass;
            _tabDown = _claimedTab = false;
            return released;
        }

        if (_tabDown) return _claimedTab ? TaskViewKeyAction.Consume : TaskViewKeyAction.Pass;
        _tabDown = true;
        if (ctrlOrAlt) return TaskViewKeyAction.Pass;

        if (windowsHeld && !windowsUsedForTaskView)
        {
            if (shift) return TaskViewKeyAction.Pass;
            _claimedTab = true;
            return TaskViewKeyAction.Toggle;
        }

        if (!overviewFocused && !windowsHeld) return TaskViewKeyAction.Pass;
        _claimedTab = true;
        return shift ? TaskViewKeyAction.SelectPrevious : TaskViewKeyAction.SelectNext;
    }
}
