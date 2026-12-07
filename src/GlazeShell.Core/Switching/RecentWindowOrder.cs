namespace GlazeShell.Core.Switching;

public sealed class RecentWindowOrder
{
    private const int Capacity = 64;
    private const int VisitCapacity = 96;
    private readonly List<long> _handles = [];
    private readonly Queue<(long Handle, int Process)> _visits = [];
    private readonly Dictionary<(long Handle, int Process), int> _counts = [];
    private (long Handle, int Process) _previousVisit;

    public void ObserveForeground(long handle, int processId)
    {
        if (handle == 0 || processId <= 0) return;
        Touch(handle);
        var key = (handle, processId);
        if (key == _previousVisit) return;
        _previousVisit = key;
        _visits.Enqueue(key);
        _counts[key] = _counts.GetValueOrDefault(key) + 1;
        if (_visits.Count <= VisitCapacity) return;

        var old = _visits.Dequeue();
        if (_counts[old] == 1) _counts.Remove(old);
        else _counts[old]--;
    }

    public void Touch(long handle)
    {
        if (handle == 0)
        {
            return;
        }

        _handles.Remove(handle);
        _handles.Insert(0, handle);

        if (_handles.Count > Capacity)
        {
            _handles.RemoveAt(Capacity);
        }
    }

    public IReadOnlyList<SwitchableWindow> Order(IReadOnlyList<SwitchableWindow> windows)
    {
        var ranks = new Dictionary<long, int>(_handles.Count);

        for (var i = 0; i < _handles.Count; i++)
        {
            ranks.Add(_handles[i], i);
        }

        return windows.OrderBy(window => ranks.GetValueOrDefault(window.Handle, int.MaxValue))
            .Select(window => window with { RecentActivationCount = _counts.GetValueOrDefault((window.Handle, window.ProcessId)) })
            .ToArray();
    }
}
