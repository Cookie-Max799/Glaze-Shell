using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;

namespace GlazeShell.Windows.SystemEvents;

/// <summary>
/// Публикует <see cref="ProcessStarted"/> и <see cref="ProcessExited"/> по снимкам
/// списка процессов.
/// </summary>
/// <remarks>
/// <para>
/// Событие «процесс запущен» в Windows отсутствует: <c>SetWinEventHook</c> работает с окнами,
/// ETW требует трассировки с правами администратора, а WMI-события требуют службы, которая
/// часто отключена, и заметного объёма кода. Поэтому источник сверяет один системный снимок
/// через заданный интервал и публикует только разницу.
/// </para>
/// <para>
/// Снимок стоит одного перечисления процессов: имя и путь читаются только для новых
/// процессов, а для уже известных используется кэш предыдущего снимка. Поэтому цена
/// прохода в установившемся состоянии не зависит от количества запущенных программ.
/// Первый снимок — базовый и событий не порождает: процессы, работающие до запуска
/// Glaze Shell, не считаются только что запущенными.
/// </para>
/// <para>
/// Если на события никто не подписан, перечисление не выполняется вовсе.
/// </para>
/// </remarks>
internal sealed class ProcessEventMonitor : IDisposable
{
    private readonly IEventManager _events;
    private readonly IProcessSnapshotSource _source;
    private readonly Action<Exception> _errorHandler;
    private readonly TimeSpan _interval;
    private Dictionary<int, ProcessEntry> _snapshot = [];
    private readonly object _sync = new();
    private readonly Timer _timer;

    private int _probing;
    private bool _started;
    private volatile bool _disposed;

    internal ProcessEventMonitor(IEventManager events, ProcessWatchOptions options, Action<Exception> errorHandler)
        : this(events, options, errorHandler, new SystemProcessSnapshotSource())
    {
    }

    internal ProcessEventMonitor(
        IEventManager events,
        ProcessWatchOptions options,
        Action<Exception> errorHandler,
        IProcessSnapshotSource source)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _errorHandler = errorHandler ?? throw new ArgumentNullException(nameof(errorHandler));
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _interval = (options ?? throw new ArgumentNullException(nameof(options))).Validate().Interval;
        _timer = new Timer(OnTick, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    internal bool Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_started)
        {
            throw new InvalidOperationException("The process event monitor has already been started.");
        }

        _started = true;

        try
        {
            _snapshot = ReadSnapshot(_snapshot);
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            // Базовая линия недоступна: события запуска по-прежнему публикуются после
            // первого успешного снимка, но первый из них будет выглядеть как массовый запуск.
            _errorHandler(exception);
        }

        _timer.Change(_interval, _interval);
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Dispose();

        lock (_sync)
        {
            _snapshot = [];
        }
    }

    private void OnTick(object? state)
    {
        if (_disposed || !HasListeners())
        {
            return;
        }

        // Перечисление не должно накладываться на себя: интервал меньше времени прохода
        // просто приводит к пропуску такта, а не к двум параллельным проходам.
        if (Interlocked.CompareExchange(ref _probing, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Probe();
        }
        catch (Exception exception) when (IsRecoverable(exception))
        {
            _errorHandler(exception);
        }
        finally
        {
            Volatile.Write(ref _probing, 0);
        }
    }

    private bool HasListeners() => _events.HasSubscribers<ProcessStarted>() || _events.HasSubscribers<ProcessExited>();

    private void Probe()
    {
        Dictionary<int, ProcessEntry> previous;
        lock (_sync)
        {
            if (_disposed) return;
            previous = _snapshot;
        }

        var current = ReadSnapshot(previous);
        lock (_sync)
        {
            if (_disposed) return;
            _snapshot = current;
        }

        // Выход публикуется раньше запуска: перезапуск приложения должен читаться
        // как «закрыто, затем открыто», а не наоборот.
        foreach (var (pid, entry) in previous)
        {
            if (_disposed) return;
            if (!current.ContainsKey(pid))
                _events.Publish(new ProcessExited(pid, entry.Name, entry.ExecutablePath));
        }

        foreach (var (pid, entry) in current)
        {
            if (_disposed) return;
            if (!previous.ContainsKey(pid))
                _events.Publish(new ProcessStarted(pid, entry.Name, entry.ExecutablePath));
        }
    }

    private Dictionary<int, ProcessEntry> ReadSnapshot(Dictionary<int, ProcessEntry> previous)
    {
        var entries = _source.Capture(pid => !previous.ContainsKey(pid));
        var current = new Dictionary<int, ProcessEntry>(entries.Count);
        foreach (var entry in entries)
        {
            current[entry.ProcessId] = previous.TryGetValue(entry.ProcessId, out var cached)
                ? cached : new ProcessEntry(entry.Name, entry.ExecutablePath);
        }
        return current;
    }

    private static bool IsRecoverable(Exception exception) =>
        exception is not OutOfMemoryException and not StackOverflowException;

    private readonly record struct ProcessEntry(string Name, string? ExecutablePath);
}
