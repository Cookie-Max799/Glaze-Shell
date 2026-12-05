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
    private const int QuickTapThresholdMilliseconds = 120;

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
    private WindowSwitchSession? _committingSession;
    private CancellationTokenSource? _desktopSwitch;
    private (bool Restore, bool ResetHook)? _deferredKeyboardCommit;
    internal Action<nint>? KeepPanelsAbove { get; set; }
    private nint _sourceForeground;
    private bool _disposed;

    public event Action<bool>? OverviewVisibilityChanged;
    private bool _overviewChromeVisible;
    internal event Action? PanelSwitchStarted;
    internal event Action<bool>? PanelSwitchEnded;
    internal event Action<bool>? PanelActivationFinished;
    private bool _panelActivationPending;
    internal event Action<Guid, string>? DesktopChanged;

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
        _interceptor.TabRequested += OnTabRequested;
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
        _interceptor.TabRequested -= OnTabRequested;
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

    private void OnTabRequested(int direction) => RunOnUi(() =>
    {
        if (_panelRevealed && _window is { } window && _session is { } session && session != _committingSession)
        {
            var next = window.GetTabSelection(session.SelectedIndex, direction);
            if (session.Select(next))
            {
                window.SetSelection(next);
            }
        }
        else
        {
            MoveSelection(direction);
        }
    });

    private void MoveSelection(int delta)
    {
        if (_session is null || _session == _committingSession || !_session.Move(delta) || !_panelRevealed)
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
        if (_panelRevealed && _committingSession is null && _session is { } session)
        {
            _window?.ResizeSelection(session.SelectedIndex, direction);
        }
    });

    private void OnCommitRequested(bool restore, bool waitForAltRelease) =>
        RunOnUi(() => Commit(restore, resetHook: false, keyboard: waitForAltRelease));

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

        _ = OverlayWindow.TryGetForegroundWindow(out var foreground, out _);
        _sourceForeground = foreground;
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

        _activationVersion++;
        _panelActivationPending = false;
        _session = new WindowSwitchSession(windows, (long)foreground, backwards);
        PanelSwitchStarted?.Invoke();

        _hidden.Clear();
        _panelRevealed = false;

        _monitor = monitor;

        _guardTimer.Start();
        var delay = Math.Max(QuickTapThresholdMilliseconds, _settings.GetSettings().AltTabPanelDelayMs);
        _showTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _showTimer.Start();
    }

    private void RevealPanel()
    {
        if (_session is not { } session || _panelRevealed || _committingSession is not null || !OverlayWindow.IsAltKeyDown())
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
            _panelRevealed = _window!.ShowOverview(session.Items, session.SelectedIndex, monitor,
                HasCompactDesktopStrip?.Invoke(monitor) == true);
            if (_panelRevealed)
            {
                SetOverviewChromeVisible(true);
            }
        }
        catch
        {
            EndSession(null);
            throw;
        }
    }

    private void Commit(bool restoreMinimized, bool resetHook = true, bool keyboard = false) =>
        _ = CommitAsync(restoreMinimized, resetHook, keyboard);

    private async Task CommitAsync(bool restoreMinimized, bool resetHook, bool keyboard)
    {
        var session = _session;
        if (_editingDesktop || _desktopSwitch is not null || session is null || _committingSession == session)
        {
            return;
        }

        if (keyboard && _panelRevealed && _window?.HasPressedPreview == true)
        {
            _deferredKeyboardCommit = (restoreMinimized || _deferredKeyboardCommit?.Restore == true, resetHook);
            return;
        }

        _committingSession = session;
        var selected = session.Selected;
        var restore = _panelRevealed || (selected is not null && _hidden.Contains(selected)) ||
            restoreMinimized || _settings.GetSettings().AltTabRestoreMinimized;
        var foreground = _sourceForeground;
        var version = _activationVersion;
        _showTimer.Stop();
        var origin = selected is not null && _panelRevealed && !_themes.ReduceMotion
            ? _window?.GetSelectionBounds(session.SelectedIndex) : null;
        if (selected is not null) BeginPanelDismissal();
        if (selected is not null && origin is { } bounds && PlayWindowTransition is { } play)
        {
            var transition = play((nint)selected.Handle, bounds, WindowTransitionKind.OpenFromOverview);
            if (!transition.IsCompleted) _window?.BeginCommitTransition();
            await transition;
            if (_session != session || version != _activationVersion) return;
        }
        EndSession(selected, resetHook);
        if (selected is null || version != _activationVersion)
        {
            return;
        }

        var canActivate = !keyboard || !OverlayWindow.IsAltKeyDown();
        if (keyboard && canActivate)
        {
            ApplicationActivationService.CloseKeyboardMenu(foreground);
        }

        if (ApplicationActivationService.IsForeground(selected) ||
            (canActivate && ApplicationActivationService.Activate(selected, restore, retry: true)))
        {
            _recent.Touch(selected.Handle);
            FinishPanelActivation(succeeded: true);
        }
        else
        {
            _ = RetryActivationAsync(selected, restore, foreground, version, attempt: 0, keyboard);
        }
    }

    private async Task RetryActivationAsync(SwitchableWindow selected, bool restore, nint foreground, int version, int attempt, bool keyboard)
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
                _recent.Touch(selected.Handle);
                FinishPanelActivation(succeeded: true);
                return;
            }

            _ = OverlayWindow.TryGetForegroundWindow(out var active, out var processId);
            if (active != 0 && active != foreground && processId != selected.ProcessId && !ShellForeground.IsDesktopOrShellUi(active, processId))
            {
                FinishPanelActivation(succeeded: false);
                return;
            }

            if (keyboard && OverlayWindow.IsAltKeyDown())
            {
                if (attempt < 8)
                {
                    _ = RetryActivationAsync(selected, restore, foreground, version, attempt + 1, keyboard);
                }
                else
                {
                    FinishPanelActivation(succeeded: false);
                }

                return;
            }

            if (keyboard)
            {
                ApplicationActivationService.CloseKeyboardMenu(foreground);
            }

            if (ApplicationActivationService.Activate(selected, restore, retry: attempt > 0 || !keyboard))
            {
                _recent.Touch(selected.Handle);
                FinishPanelActivation(succeeded: true);
            }
            else if (attempt < 5)
            {
                _ = RetryActivationAsync(selected, restore, foreground, version, attempt + 1, keyboard);
            }
            else
            {
                FinishPanelActivation(succeeded: false);
                _logger.Write(GlazeLogLevel.Warning, "AltTab", "Windows did not activate the selected window.");
            }
        }));
    }

    private void BeginPanelDismissal()
    {
        if (_panelActivationPending) return;

        _panelActivationPending = true;
        _window?.PrepareCommitHandoff();
        PanelSwitchEnded?.Invoke(true);
        SetOverviewChromeVisible(false);
    }

    private void SetOverviewChromeVisible(bool visible)
    {
        if (_overviewChromeVisible == visible) return;

        _overviewChromeVisible = visible;
        OverviewVisibilityChanged?.Invoke(visible);
    }

    private void FinishPanelActivation(bool succeeded)
    {
        if (!_panelActivationPending) return;

        _panelActivationPending = false;
        PanelActivationFinished?.Invoke(succeeded);
    }

    private void Cancel() => EndSession(null);

    private void EndSession(SwitchableWindow? selected, bool resetHook = true)
    {
        var hadSession = _session is not null;
        _showTimer.Stop();
        _guardTimer.Stop();
        _session = null;
        _committingSession = null;
        _deferredKeyboardCommit = null;
        _desktopSwitch?.Cancel();
        _desktopSwitch = null;
        _monitor = null;
        if (resetHook)
        {
            _interceptor.ResetSwitching();
        }

        if (hadSession)
        {
            if (selected is not null)
                BeginPanelDismissal();
            else
            {
                _panelActivationPending = false;
                PanelSwitchEnded?.Invoke(false);
            }
        }
        else if (selected is null && _panelActivationPending)
        {
            _activationVersion++;
            FinishPanelActivation(succeeded: false);
        }

        if (_panelRevealed)
        {
            _panelRevealed = false;
            try
            {
                _window?.HideOverview(animate: selected is null);
            }
            finally
            {
                SetOverviewChromeVisible(false);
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

    private void HideSelected() => _ = HideSelectedAsync();

    private async Task HideSelectedAsync()
    {
        if (_session is not { Selected: { } selected } session)
        {
            return;
        }

        if (_panelRevealed && !_themes.ReduceMotion && !_hidden.Contains(selected) &&
            PlayWindowTransition is { } play && _window?.GetSelectionBounds(session.SelectedIndex) is { } origin)
        {
            await play((nint)selected.Handle, origin, WindowTransitionKind.MinimizeToOverview);
        }

        if (_session == session && ApplicationActivationService.Minimize(selected))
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

    internal Func<MonitorInfo, bool>? HasCompactDesktopStrip { get; set; }
    internal Func<IReadOnlyList<PixelRect>>? GetOverviewBarBounds { get; set; }
    internal Func<double, double, Guid?>? FindTopBarDesktop { get; set; }
    internal Action? DesktopListChanged { get; set; }

    internal void SwitchOverviewDesktop(Guid id) => _ = SwitchOverviewDesktopAsync(id);

    private async Task SwitchOverviewDesktopAsync(Guid id)
    {
        if (!_panelRevealed || _editingDesktop || _desktopSwitch is not null || _window is not { } window)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _desktopSwitch = cancellation;
        try
        {
            if (!_themes.ReduceMotion)
            {
                await window.AnimateDesktopSwitchAsync(cancellation.Token);
            }

            var switched = false;
            if (VirtualDesktopStrip.TrySwitch(id))
            {
                for (var attempt = 0; attempt < 6; attempt++)
                {
                    if (VirtualDesktopStrip.Read().Any(desktop => desktop.Id == id && desktop.IsCurrent))
                    {
                        switched = true;
                        break;
                    }
                    await Task.Delay(45, cancellation.Token);
                }
            }

            if (switched)
            {
                var name = VirtualDesktopStrip.Read().FirstOrDefault(desktop => desktop.Id == id)?.Name ?? "Рабочий стол";
                Cancel();
                DesktopChanged?.Invoke(id, name);
                return;
            }

            window.SetDesktopSwitchProgress(0);
            window.ShowDesktopSwitchFailure();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "The desktop switch could not be completed.", exception);
            if (!cancellation.IsCancellationRequested)
            {
                window.SetDesktopSwitchProgress(0);
                window.ShowDesktopSwitchFailure();
            }
        }
        finally
        {
            if (ReferenceEquals(_desktopSwitch, cancellation)) _desktopSwitch = null;
        }
    }

    internal void RenameOverviewDesktop(VirtualDesktopSlot desktop) => OnEditDesktopRequested(desktop, remove: false);

    internal void RemoveOverviewDesktop(VirtualDesktopSlot desktop) => OnEditDesktopRequested(desktop, remove: true);

    internal void UpdateOverviewLayout()
    {
        if (_panelRevealed && !_editingDesktop && _session is { } session && session != _committingSession)
        {
            _window?.UpdateDesktopPanelLayout();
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
        window.PreviewInteractionCompleted += FinishDeferredKeyboardCommit;
        window.KeepPanelsAbove = hwnd =>
        {
            if (_overviewChromeVisible && _committingSession is null && !_panelActivationPending)
                KeepPanelsAbove?.Invoke(hwnd);
        };
        window.EditDesktopRequested += OnEditDesktopRequested;
        window.DesktopSwitchRequested += SwitchOverviewDesktop;
        window.DesktopListChanged += () => DesktopListChanged?.Invoke();
        window.GetOverviewBarBounds = GetOverviewBarBounds;
        window.FindTopBarDesktop = FindTopBarDesktop;
        window.CanMovePreviewToDesktop = () => _settings.GetSettings().OverviewDesktopDrag;
        window.MovePreviewToDesktop = (index, desktop) =>
        {
            if (!_settings.GetSettings().OverviewDesktopDrag || _session is not { } session ||
                index < 0 || index >= session.Items.Count) return false;
            var item = session.Items[index];
            if (!VirtualDesktopStrip.TryMoveWindow((nint)item.Handle, desktop)) return false;
            _hidden.Remove(item);
            session.Select(index);
            session.RemoveSelected();
            if (session.Items.Count == 0) EndSession(null);
            else window.Refresh(session.Items, session.SelectedIndex);
            DesktopListChanged?.Invoke();
            return true;
        };
        _window = window;
    }

    private void FinishDeferredKeyboardCommit()
    {
        if (_deferredKeyboardCommit is { } pending)
        {
            _deferredKeyboardCommit = null;
            Commit(pending.Restore, pending.ResetHook, keyboard: true);
        }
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
                _interceptor.SetEnabled(_enabled);
                if (_session is { } session && OverlayWindow.IsAltKeyDown() && _monitor is not null)
                {
                    try
                    {
                        var selected = session.Selected?.Handle;
                        var windows = _provider.Snapshot(_recent);
                        var refreshed = new WindowSwitchSession(windows, 0, backwards: false);
                        var index = windows.ToList().FindIndex(item => item.Handle == selected);
                        if (index >= 0) _ = refreshed.Select(index);
                        _session = refreshed;
                        window.RefreshAfterDesktopEdit(refreshed.Items, refreshed.SelectedIndex);
                        DesktopListChanged?.Invoke();
                        _guardTimer.Start();
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                    {
                        _logger.Write(GlazeLogLevel.Warning, "AltTab", "The overview could not refresh after editing the desktop.", exception);
                        Cancel();
                    }
                }
                else
                {
                    Cancel();
                }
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
