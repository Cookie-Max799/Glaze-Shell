using System.Globalization;
using GlazeShell.App.Theming;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.Data.Persistence;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;

namespace GlazeShell.App;

public sealed class AppSwitcherController : IDisposable
{
    private static readonly TimeSpan GuardInterval = TimeSpan.FromMilliseconds(100);

    private readonly ISettingsManager _settings;
    private readonly IMonitorManager _monitors;
    private readonly ThemeApplicator _themes;
    private readonly IEventManager _events;
    private readonly DispatcherQueue _dispatcher;
    private readonly FileLogger _logger;
    private readonly JsonUserDataStore _store;

    private readonly SwitchableApplicationProvider _provider = new();
    private readonly RecentWindowOrder _recent = new();
    private readonly HashSet<SwitchableWindow> _hidden = [];

    private readonly AltTabInterceptor _interceptor;
    private readonly DispatcherQueueTimer _showTimer;
    private readonly DispatcherQueueTimer _guardTimer;
    private readonly IDisposable _foregroundSubscription;

    private AppSwitcherWindow? _window;
    private MonitorInfo? _monitor;
    private WindowSwitchSession? _session;
    private bool _panelRevealed;
    private bool _editingDesktop;
    private bool _enabled;
    private int _activationVersion;
    private bool _disposed;

    public event Action<bool>? OverviewVisibilityChanged;

    internal Func<nint, PixelRect?, WindowTransitionKind, Task>? PlayWindowTransition { get; set; }

    internal Func<global::Windows.Graphics.RectInt32?>? DockBounds { get; set; }

    public AppSwitcherController(
        ISettingsManager settings,
        IMonitorManager monitors,
        ThemeApplicator themes,
        IEventManager events,
        DispatcherQueue dispatcher,
        FileLogger logger,
        JsonUserDataStore store)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _monitors = monitors ?? throw new ArgumentNullException(nameof(monitors));
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _store = store ?? throw new ArgumentNullException(nameof(store));

        _interceptor = new AltTabInterceptor();

        _interceptor.SwitchStarted += OnSwitchStarted;
        _interceptor.MoveRequested += OnMoveRequested;
        _interceptor.MoveRowRequested += OnMoveRowRequested;
        _interceptor.CancelRequested += OnCancelRequested;
        _interceptor.CloseRequested += OnCloseRequested;
        _interceptor.HideRequested += OnHideRequested;
        _interceptor.ResetLayoutRequested += OnResetLayoutRequested;
        _interceptor.ResizeRequested += OnResizeRequested;
        _interceptor.CommitRequested += OnCommitRequested;
        _interceptor.WindowCycleRequested += OnWindowCycleRequested;

        _showTimer = dispatcher.CreateTimer();
        _showTimer.IsRepeating = false;
        _showTimer.Tick += OnShowTimerTick;

        _guardTimer = dispatcher.CreateTimer();
        _guardTimer.Interval = GuardInterval;
        _guardTimer.Tick += OnGuardTimerTick;

        _foregroundSubscription = _events.Subscribe<ForegroundWindowChanged>(OnForegroundChanged);
    }

    /// <summary>
    /// Устанавливает хук. Возвращает <see langword="false"/>, если перехват недоступен:
    /// тогда системный Alt+Tab продолжает работать как обычно.
    /// </summary>
    public bool Start()
    {
        if (_disposed)
        {
            return false;
        }

        if (_interceptor.Start())
        {
            SetEnabled(true);
            _ = Task.Run(_provider.Warm);
            return true;
        }

        _logger.Write(
            GlazeLogLevel.Warning,
            "AltTab",
            "The Alt+Tab hook was not installed; the system window switcher stays in place.");
        return false;
    }

    /// <summary>Включает или выключает перехват без снятия хука.</summary>
    public void SetEnabled(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _enabled = enabled;
        _interceptor.SetEnabled(enabled && !_editingDesktop);

        if (!enabled)
        {
            RunOnUi(() => Cancel());
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        _showTimer.Stop();
        _guardTimer.Stop();
        _showTimer.Tick -= OnShowTimerTick;
        _guardTimer.Tick -= OnGuardTimerTick;

        _interceptor.SwitchStarted -= OnSwitchStarted;
        _interceptor.MoveRequested -= OnMoveRequested;
        _interceptor.MoveRowRequested -= OnMoveRowRequested;
        _interceptor.CancelRequested -= OnCancelRequested;
        _interceptor.CloseRequested -= OnCloseRequested;
        _interceptor.HideRequested -= OnHideRequested;
        _interceptor.ResetLayoutRequested -= OnResetLayoutRequested;
        _interceptor.ResizeRequested -= OnResizeRequested;
        _interceptor.CommitRequested -= OnCommitRequested;
        _interceptor.WindowCycleRequested -= OnWindowCycleRequested;
        _interceptor.Dispose();

        _foregroundSubscription.Dispose();

        EndSession(null);
        _window?.Close();
        _window = null;
    }

    private void OnSwitchStarted(bool backwards) => RunOnUi(() => BeginSwitch(backwards));

    private void OnMoveRequested(int delta) => RunOnUi(() => MoveSelection(delta));

    private void MoveSelection(int delta)
    {
        if (_session is null || !_session.Move(delta) || !_panelRevealed)
        {
            return;
        }

        _window?.SetSelection(_session.SelectedIndex);
    }

    private void OnMoveRowRequested(int delta) =>
        RunOnUi(() => MoveSelection(delta * (_panelRevealed ? _window!.Columns : 1)));

    private void OnCancelRequested() => RunOnUi(() => EndSession(null, resetHook: false));

    private void OnCloseRequested() => RunOnUi(CloseSelected);

    private void OnHideRequested() => RunOnUi(HideSelected);

    private void OnResetLayoutRequested() => RunOnUi(() =>
    {
        if (_session is { } session)
        {
            _window?.ResetLayout(session.SelectedIndex);
        }
    });

    private void OnResizeRequested(int direction) => RunOnUi(() =>
    {
        if (_panelRevealed && _session is { } session)
        {
            _window?.ResizeSelection(session.SelectedIndex, direction);
        }
    });

    private void OnCommitRequested(bool shift) => RunOnUi(() => Commit(shift, resetHook: false, keyboard: true));

    private void OnWindowCycleRequested() => RunOnUi(() =>
    {
        try
        {
            _ = ApplicationActivationService.CycleForegroundWindow();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Switching windows of the current application failed.", exception);
        }
    });

    private void BeginSwitch(bool backwards)
    {
        if (_disposed || _session is not null)
        {
            return;
        }

        _activationVersion++;
        _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out _);
        _recent.Touch((long)foreground);

        IReadOnlyList<SwitchableWindow> windows;

        try
        {
            windows = _provider.Snapshot(_recent);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "The window snapshot failed.", exception);
            return;
        }

        var monitor = ResolveMonitor();

        if (monitor is null)
        {
            return;
        }

        _session = new WindowSwitchSession(windows, (long)foreground, backwards);

        _hidden.Clear();
        _panelRevealed = false;

        _monitor = monitor;

        _guardTimer.Start();
        var delay = _settings.GetSettings().AltTabPanelDelayMs;

        if (delay <= 0)
        {
            Invoke(RevealPanel);
        }
        else
        {
            _showTimer.Interval = TimeSpan.FromMilliseconds(delay);
            _showTimer.Start();
        }
    }

    private void RevealPanel()
    {
        if (_session is not { } session || _panelRevealed)
        {
            return;
        }

        if (_monitor is not { } monitor)
        {
            return;
        }

        EnsureWindow();
        _panelRevealed = true;
        try
        {
            _window!.ShowOverview(session.Items, session.SelectedIndex, monitor);
            OverviewVisibilityChanged?.Invoke(true);
        }
        catch
        {
            EndSession(null);
            throw;
        }
    }

    private void Commit(bool restoreMinimized, bool resetHook = true, bool keyboard = false)
    {
        if (_editingDesktop)
        {
            return;
        }

        var origin = _panelRevealed && _session is { } session ? _window?.GetSelectionBounds(session.SelectedIndex) : null;
        var selected = _session?.Selected;
        var restore = _panelRevealed || (selected is not null && _hidden.Contains(selected));
        restore |= restoreMinimized || _settings.GetSettings().AltTabRestoreMinimized;
        _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out _);
        var activated = false;
        try
        {
            if (keyboard && !OverlayWindow.IsAltKeyDown())
            {
                ApplicationActivationService.CloseKeyboardMenu(foreground);
            }

            activated = selected is not null && (!keyboard || !OverlayWindow.IsAltKeyDown()) &&
                ApplicationActivationService.Activate(selected, restore);
        }
        finally
        {
            EndSession(selected, resetHook);
        }

        if (selected is null)
        {
            return;
        }

        if (activated)
        {
            OnWindowActivated(selected, origin);
        }
        else
        {
            _ = RetryActivationAsync(selected, restore, foreground, _activationVersion, attempt: 0, keyboard, origin);
        }
    }

    private async Task RetryActivationAsync(SwitchableWindow selected, bool restore, nint foreground, int version, int attempt, bool keyboard, PixelRect? origin)
    {
        await Task.Delay(attempt == 0 ? 32 : 65 * attempt).ConfigureAwait(false);
        _ = _dispatcher.TryEnqueue(() => Invoke(() =>
        {
            if (version != _activationVersion)
            {
                return;
            }

            if (ApplicationActivationService.IsForeground(selected))
            {
                OnWindowActivated(selected, origin);
                return;
            }

            _ = OverlayWindow.TryGetForegroundWindow(out var active, out _);
            if (active != 0 && active != (nint)selected.Handle && active != foreground)
            {
                return;
            }

            if (keyboard)
            {
                ApplicationActivationService.CloseKeyboardMenu(foreground);
            }

            if (ApplicationActivationService.Activate(selected, restore, retry: attempt > 0 || !keyboard))
            {
                OnWindowActivated(selected, origin);
            }
            else if (attempt < 3)
            {
                _ = RetryActivationAsync(selected, restore, foreground, version, attempt + 1, keyboard, origin);
            }
            else
            {
                _logger.Write(GlazeLogLevel.Warning, "AltTab", "Windows did not activate the selected window.");
            }
        }));
    }

    private void OnWindowActivated(SwitchableWindow selected, PixelRect? origin)
    {
        _recent.Touch(selected.Handle);
        if (!_themes.ReduceMotion && PlayWindowTransition is { } play)
        {
            _ = play((nint)selected.Handle, origin, WindowTransitionKind.Open);
        }
    }

    private void Cancel() => EndSession(null);

    private void EndSession(SwitchableWindow? selected, bool resetHook = true)
    {
        _showTimer.Stop();
        _guardTimer.Stop();
        _session = null;
        _monitor = null;
        if (resetHook)
        {
            _interceptor.ResetSwitching();
        }

        if (_panelRevealed)
        {
            _panelRevealed = false;
            try
            {
                _window?.HideOverview();
            }
            finally
            {
                OverviewVisibilityChanged?.Invoke(false);
            }
        }

        foreach (var window in _hidden)
        {
            if (window != selected)
            {
                ApplicationActivationService.Restore(window);
            }
        }

        _hidden.Clear();
    }

    private void CloseSelected()
    {
        if (_session is not { Selected: { } selected } session)
        {
            return;
        }

        if (!ApplicationActivationService.Close(selected))
        {
            return;
        }

        if (_hidden.Remove(selected))
        {
            ApplicationActivationService.Restore(selected);
        }

        session.RemoveSelected();
        if (_panelRevealed)
        {
            _window?.Refresh(session.Items, session.SelectedIndex);
        }
    }

    private void HideSelected()
    {
        if (_session?.Selected is { } selected && ApplicationActivationService.Minimize(selected))
        {
            _hidden.Add(selected);
        }
    }

    private void OnShowTimerTick(DispatcherQueueTimer sender, object args)
    {
        _showTimer.Stop();

        if (_session is not null && !_panelRevealed)
        {
            Invoke(RevealPanel);
        }
    }

    private void OnGuardTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_session is null)
        {
            _guardTimer.Stop();
            return;
        }

        if (!OverlayWindow.IsAltKeyDown())
        {
            // Страховка от потерянного события: Alt уже отпущен, режим завершается.
            Commit(restoreMinimized: false, keyboard: true);
        }
    }

    private void OnForegroundChanged(ForegroundWindowChanged changed)
    {
        if (changed.Window is { } window &&
            long.TryParse(window.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle))
        {
            RunOnUi(() => _recent.Touch(handle));
        }
    }

    private MonitorInfo? ResolveMonitor()
    {
        try
        {
            // Активное окно важнее курсора: Alt+Tab нажимают с клавиатуры, и курсор
            // может остаться на другом мониторе. Курсор — запасной вариант.
            if (OverlayWindow.TryGetForegroundWindow(out var hwnd, out _))
            {
                var windowId = string.Create(CultureInfo.InvariantCulture, $"{hwnd:X}");

                if (_monitors.GetMonitorForWindow(windowId) is { } activeMonitor)
                {
                    return activeMonitor;
                }
            }

            if (OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) &&
                _monitors.GetMonitorForPoint(x, y) is { } cursorMonitor)
            {
                return cursorMonitor;
            }

            return _monitors.GetPrimaryMonitor();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Resolving the target monitor failed.", exception);
            return null;
        }
    }

    private void EnsureWindow()
    {
        if (_window is not null)
        {
            return;
        }

        var window = new AppSwitcherWindow(_themes, () => DockBounds?.Invoke(), _store, _logger);

        window.ItemActivated += OnWindowItemActivated;
        window.EditDesktopRequested += OnEditDesktopRequested;
        window.DesktopSwitched += Cancel;
        _window = window;
    }

    private async void OnEditDesktopRequested(VirtualDesktopSlot desktop, bool remove)
    {
        if (!_panelRevealed || _editingDesktop || _window is not { } window)
        {
            return;
        }

        _editingDesktop = true;
        _guardTimer.Stop();
        _interceptor.SetEnabled(false);
        try
        {
            await window.EditDesktopAsync(desktop, remove);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "The desktop edit dialog could not be shown.");
        }
        finally
        {
            _editingDesktop = false;
            if (!_disposed)
            {
                Cancel();
                _interceptor.SetEnabled(_enabled);
            }
        }
    }

    private void OnWindowItemActivated(int index)
    {
        if (_session is null)
        {
            return;
        }

        if (_session.Select(index) || index == _session.SelectedIndex)
        {
            Commit(restoreMinimized: true);
        }
    }

    private void RunOnUi(Action action)
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.HasThreadAccess)
        {
            Invoke(action);
            return;
        }

        _ = _dispatcher.TryEnqueue(() => Invoke(action));
    }

    private void Invoke(Action action)
    {
        try
        {
            if (!_disposed)
            {
                action();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Error, "AltTab", "The window switcher failed.", exception);
        }
    }
}
