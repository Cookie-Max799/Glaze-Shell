using System.Collections.Concurrent;
using System.Drawing;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.WindowManagement;

internal sealed class WindowEventMonitor : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(2);

    private const uint ObjectIdWindow = 0;

    private readonly IEventManager _events;
    private readonly bool _skipOwnProcess;
    private readonly WinEventProc _callback;
    private readonly ConcurrentDictionary<nint, WindowInfo> _known = new();
    private readonly Dictionary<nint, CloseCandidate> _closeCandidates = [];
    private readonly record struct CloseCandidate(uint ThreadId, Rectangle Bounds, long Sequence, uint? HiddenAt = null);
    private long _closeCandidateSequence;
    private nint _lastForeground;
    private nint _previousForeground;
    private uint _foregroundChangedAt;

    private Thread? _thread;
    private readonly List<nint> _hooks = [];
    private readonly object _hooksSync = new();
    private volatile uint _threadId;
    private int _started;

    internal WindowEventMonitor(IEventManager events, bool skipOwnProcess = true)
    {
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _skipOwnProcess = skipOwnProcess;
        _callback = OnWinEvent;
    }

    internal bool Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The window event monitor has already been started.");
        }

        var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() => ThreadMain(ready))
        {
            IsBackground = true,
            Name = "GlazeShell.WindowEvents",
        };
        _thread.Start();

        if (!ready.Wait(StartTimeout))
        {
            Stop();
            return false;
        }

        return HasHooks();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _started, 0) == 0)
        {
            return;
        }

        Stop();
    }

    private void Stop()
    {
        // Снятие хуков выполняет сам поток-владелец в finally: UnhookWinEvent из чужого
        // потока не снимает хук, а очищение списка здесь лишило бы cleanup ссылок на хуки.
        if (_thread is not null && _threadId != 0)
        {
            User32.PostThreadMessage(_threadId, User32.WmQuit, 0, 0);
        }

        _thread?.Join(TimeSpan.FromSeconds(1));
        _thread = null;
    }

    private void ThreadMain(ManualResetEventSlim ready)
    {
        try
        {
            _threadId = Kernel32.GetCurrentThreadId();

            var flags = User32.WineventOutOfContext;
            if (_skipOwnProcess)
            {
                flags |= User32.WineventSkipOwnProcess;
            }

            InstallHook(User32.EventSystemForeground, User32.EventSystemMinimizeend, flags);
            InstallHook(User32.EventObjectCreate, User32.EventObjectUncloaked, flags);

            _lastForeground = User32.GetForegroundWindow();
            _ = User32.EnumWindows((hwnd, _) =>
            {
                RememberCloseBounds(hwnd);
                return true;
            }, 0);
            RememberCloseBounds(_lastForeground);
            ready.Set();

            if (!HasHooks())
            {
                return;
            }

            while (User32.GetMessage(out var message, 0, 0, 0) > 0)
            {
                User32.TranslateMessage(ref message);
                User32.DispatchMessage(ref message);
            }
        }
        finally
        {
            UnhookAll();
            _threadId = 0;
        }
    }

    private void InstallHook(uint eventMin, uint eventMax, uint flags)
    {
        var hook = User32.SetWinEventHook(eventMin, eventMax, 0, _callback, 0, 0, flags);

        if (hook != 0)
        {
            lock (_hooksSync)
            {
                _hooks.Add(hook);
            }
        }
    }

    /// <summary>
    /// Снимает все хуки. Вызывается только с потока-владельца: список очищается под локом,
    /// потому что поток остановки читает его для проверки готовности.
    /// </summary>
    private void UnhookAll()
    {
        lock (_hooksSync)
        {
            foreach (var hook in _hooks)
            {
                User32.UnhookWinEvent(hook);
            }

            _hooks.Clear();
        }
    }

    private bool HasHooks()
    {
        lock (_hooksSync)
        {
            return _hooks.Count > 0;
        }
    }

    private void OnWinEvent(nint hook, uint winEvent, nint hwnd, uint objectId, uint childId, uint eventThread, uint eventTime)
    {
        try
        {
            HandleWinEvent(winEvent, hwnd, objectId, childId, eventThread, eventTime);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // Колбэк вызывается из нативной системы: исключение сквозь него завершило бы
            // весь процесс, поэтому ошибка наблюдателя только пишется в трассировку.
            System.Diagnostics.Trace.WriteLine($"GlazeShell.WindowEvents: an event handler failed. {exception}");
        }
    }

    private void HandleWinEvent(uint winEvent, nint hwnd, uint objectId, uint childId, uint eventThread, uint eventTime)
    {
        if (hwnd == 0 || objectId != ObjectIdWindow)
        {
            return;
        }

        switch (winEvent)
        {
            case User32.EventSystemForeground:
                if (hwnd != _lastForeground)
                {
                    _previousForeground = _lastForeground;
                    _lastForeground = hwnd;
                    _foregroundChangedAt = eventTime;
                }
                RememberCloseBounds(hwnd);
                Publish(new ForegroundWindowChanged(NativeWindowEnumerator.Read(hwnd, includeProcess: false)));
                break;

            case User32.EventObjectNameChange:
                if (childId == 0 && FileExplorer.IsFolderWindowClass(User32.GetWindowClassName(hwnd)))
                    Publish(new ExplorerFolderChanged());
                break;

            case User32.EventObjectLocationChange:
                if (childId == 0 && _closeCandidates.TryGetValue(hwnd, out var moved) && moved.ThreadId == eventThread &&
                    moved.HiddenAt is null && User32.IsWindowVisible(hwnd) && !User32.IsIconic(hwnd) &&
                    PanelOcclusion.TryGetVisibleFrame(hwnd, out var position))
                    _closeCandidates[hwnd] = moved with { Bounds = new Rectangle(position.X, position.Y, position.Width, position.Height) };
                break;

            case User32.EventObjectCreate:
            case User32.EventObjectShow:
            case User32.EventObjectUncloaked:
                if (childId == 0 && (hwnd == User32.GetForegroundWindow() || User32.GetWindow(hwnd, User32.GwOwner) == 0))
                    RememberCloseBounds(hwnd);
                PublishAppearance(hwnd, opened: true);
                break;

            case User32.EventObjectDestroy:
                if (childId == 0)
                {
                    Rectangle? bounds = null;
                    uint? hiddenAt = null;
                    if (_closeCandidates.Remove(hwnd, out var candidate) && candidate.ThreadId == eventThread &&
                        (candidate.HiddenAt is null || unchecked(eventTime - candidate.HiddenAt.Value) <= 400))
                    {
                        bounds = candidate.Bounds;
                        hiddenAt = candidate.HiddenAt;
                    }
                    Publish(new WindowDestroyed(hwnd, eventThread, eventTime, bounds, hiddenAt));
                }
                PublishAppearance(hwnd, opened: false);
                break;

            case User32.EventObjectHide:
                if (childId == 0 && _closeCandidates.TryGetValue(hwnd, out var hidden) &&
                    hidden.ThreadId == eventThread && hidden.HiddenAt is null)
                {
                    _closeCandidates[hwnd] = hidden with { HiddenAt = eventTime };
                    if ((hwnd == _lastForeground ||
                        (hwnd == _previousForeground && unchecked(eventTime - _foregroundChangedAt) <= 250)) &&
                        User32.GetWindowThreadProcessId(hwnd, out var processId) == eventThread)
                        Publish(new ForegroundWindowHidden(hwnd, processId, eventThread, eventTime, hidden.Bounds));
                }
                PublishAppearance(hwnd, opened: false);
                break;

            case User32.EventObjectCloaked:
                if (childId == 0 && _closeCandidates.TryGetValue(hwnd, out var cloaked) &&
                    cloaked.ThreadId == eventThread && cloaked.HiddenAt is null)
                    _closeCandidates[hwnd] = cloaked with { HiddenAt = eventTime };
                PublishAppearance(hwnd, opened: false);
                break;

            case User32.EventSystemMinimizestart:
                Rectangle? minimizedBounds = null;
                if (childId == 0 && _closeCandidates.Remove(hwnd, out var minimized) && minimized.ThreadId == eventThread)
                    minimizedBounds = minimized.Bounds;
                PublishState(hwnd, WindowState.Minimized, childId == 0 ? eventTime : null, minimizedBounds);
                break;

            case User32.EventSystemMinimizeend:
                if (childId == 0) RememberCloseBounds(hwnd);
                PublishState(hwnd, NativeWindowEnumerator.Read(hwnd, includeProcess: false) is { } restored
                    ? restored.State
                    : WindowState.Normal);
                break;
        }
    }

    private void RememberCloseBounds(nint hwnd)
    {
        var threadId = User32.GetWindowThreadProcessId(hwnd, out var processId);
        if (threadId == 0 || User32.GetAncestor(hwnd, 2 /* GA_ROOT */) != hwnd ||
            (_skipOwnProcess && processId == Environment.ProcessId) ||
            !PanelOcclusion.TryGetOccludingWindowBounds(hwnd, out var bounds)) return;
        var (x, y, width, height) = bounds;
        _closeCandidates.Remove(hwnd);
        if (_closeCandidates.Count >= 64)
            _closeCandidates.Remove(_closeCandidates.MinBy(entry => entry.Value.Sequence).Key);
        _closeCandidates.Add(hwnd, new CloseCandidate(threadId, new Rectangle(x, y, width, height), ++_closeCandidateSequence));
    }

    private void PublishAppearance(nint hwnd, bool opened)
    {
        if (opened)
        {
            var window = NativeWindowEnumerator.Read(hwnd, includeProcess: false);

            if (window is not null)
            {
                _known[hwnd] = window;
                Publish(new WindowOpened(window));
            }

            return;
        }

        // При закрытии окно уже разрушается, и свежее чтение возвращает заглушку
        // «(безымянное окно)» вместо настоящего заголовка. Поэтому берётся заголовок,
        // запомненный при открытии окна.
        var closed = _known.GetValueOrDefault(hwnd);
        _known.TryRemove(hwnd, out _);

        closed ??= NativeWindowEnumerator.Read(hwnd, includeProcess: false);

        if (closed is not null)
        {
            Publish(new WindowClosed(closed));
        }
    }

    private void PublishState(nint hwnd, WindowState state, uint? minimizeTime = null, Rectangle? minimizeBounds = null)
    {
        var window = NativeWindowEnumerator.Read(hwnd, includeProcess: false) ?? _known.GetValueOrDefault(hwnd);

        if (window is null)
        {
            return;
        }

        window = new WindowInfo(
            window.Id,
            window.Title,
            window.ProcessId,
            window.ProcessName,
            window.ExecutablePath,
            window.Type,
            state,
            window.IsForeground,
            window.OwnerId,
            window.CanResize,
            window.MonitorId);

        _known[hwnd] = window;
        if (minimizeTime is { } time) Publish(new WindowMinimizeStarted(window, time, minimizeBounds));
        Publish(new WindowStateChanged(window));
    }

    private void Publish(GlazeEvent glazeEvent) => _events.Publish(glazeEvent);
}
