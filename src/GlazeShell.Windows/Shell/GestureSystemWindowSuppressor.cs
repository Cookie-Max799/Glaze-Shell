using GlazeShell.Infrastructure.Logging;
using GlazeShell.Windows.Win32;

namespace GlazeShell.Windows.Shell;

public sealed class GestureSystemWindowSuppressor : IDisposable
{
    private const uint ObjectIdWindow = 0;
    private const long ChildWindowStyle = 0x40000000;

    private readonly FileLogger _logger;
    private readonly WinEventProc _callback;
    private readonly List<nint> _hooks = [];
    private readonly object _hooksSync = new();

    private Thread? _thread;
    private volatile uint _threadId;
    private int _started;
    private volatile bool _enabled;
    private volatile bool _replaceWidgets;

    public event Action<nint, uint>? SystemWindowShown;

    public GestureSystemWindowSuppressor(FileLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _callback = OnWinEvent;
    }

    /// <summary>Запускает поток с хуком. Идемпотентно: повторный вызов ничего не делает.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() => ThreadMain(ready))
        {
            IsBackground = true,
            Name = "GlazeShell.GestureSuppressor",
        };
        _thread.Start();

        if (!ready.Wait(TimeSpan.FromSeconds(5)))
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "GestureSuppressor",
                "The suppressor thread did not start in time; system windows may flash on the gesture.");
        }
    }

    /// <summary>Включает или выключает скрытие окон без пересоздания хука.</summary>
    public void SetEnabled(bool enabled, bool replaceWidgets)
    {
        _replaceWidgets = replaceWidgets;
        _enabled = enabled;
    }

    public void Dispose()
    {
        _enabled = false;
        if (Interlocked.Exchange(ref _started, 0) == 0)
        {
            return;
        }

        if (_threadId != 0)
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

            var flags = User32.WineventOutOfContext | User32.WineventSkipOwnProcess;
            InstallHook(User32.EventObjectShow, User32.EventObjectShow, flags);
            InstallHook(User32.EventObjectUncloaked, User32.EventObjectUncloaked, flags);
            InstallHook(User32.EventSystemForeground, User32.EventSystemForeground, flags);

            ready.Set();

            while (User32.GetMessage(out var message, 0, 0, 0) > 0)
            {
                User32.TranslateMessage(ref message);
                User32.DispatchMessage(ref message);
            }
        }
        finally
        {
            lock (_hooksSync)
            {
                foreach (var hook in _hooks)
                {
                    _ = User32.UnhookWinEvent(hook);
                }

                _hooks.Clear();
            }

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
        else
        {
            _logger.Write(
                GlazeLogLevel.Warning,
                "GestureSuppressor",
                $"The WinEvent hook {eventMin}..{eventMax} was not installed.");
        }
    }

    private void OnWinEvent(nint hook, uint winEvent, nint hwnd, uint objectId, uint childId, uint eventThread, uint eventTime)
    {
        try
        {
            if (objectId == ObjectIdWindow && childId == 0)
            {
                HideSystemWindow(hwnd, winEvent);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // Исключение из нативного колбэка завершило бы процесс: сбой подавления
            // не должен ронять оболочку, поэтому он только попадает в журнал.
            _logger.Write(GlazeLogLevel.Warning, "GestureSuppressor", "Suppressing a system window failed.", exception);
        }
    }

    private void HideSystemWindow(nint hwnd, uint winEvent)
    {
        if (!_enabled || !User32.IsWindowVisible(hwnd) ||
            (User32.GetWindowLongPtr(hwnd, User32.GwlStyle).ToInt64() & ChildWindowStyle) != 0 ||
            User32.GetWindowThreadProcessId(hwnd, out var processId) == 0 ||
            !ShellForeground.IsGestureSystemUi(processId, _replaceWidgets))
        {
            return;
        }

        if (winEvent == User32.EventObjectShow &&
            Dwmapi.DwmGetWindowAttribute(hwnd, Dwmapi.DwmwaCloaked, out var cloak, sizeof(int)) >= 0 && cloak != 0)
        {
            return;
        }

        _ = User32.ShowWindowAsync(hwnd, User32.SwHide);
        SystemWindowShown?.Invoke(hwnd, processId);
    }
}
