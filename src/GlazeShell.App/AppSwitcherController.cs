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
    private readonly Dictionary<long, SwitchableWindow> _closingWindows = [];

    private readonly AltTabInterceptor _interceptor;
    private readonly DispatcherQueueTimer _showTimer;
    private readonly DispatcherQueueTimer _guardTimer;
    private readonly IDisposable _foregroundSubscription;
    private readonly IDisposable _windowClosedSubscription;

    private GlobalHotkey? _overviewHotkey;
    private bool _persistentOverview;
    private AppSwitcherWindow? _window;
    private MonitorInfo? _monitor;
    private WindowSwitchSession? _session;
    private bool _panelRevealed;
    private bool _editingDesktop;
    private bool _altTabEnabled;
    private bool _keyboardHookReady;
    private int _activationVersion;
    private WindowSwitchSession? _committingSession;
    private CancellationTokenSource? _desktopSwitch;
    private (bool Restore, bool ResetHook)? _deferredKeyboardCommit;
    internal Action<nint>? KeepPanelsAbove { get; set; }
    private nint _sourceForeground;
    private bool _disposed;

    public event Action<bool>? OverviewVisibilityChanged;
    internal event Action<bool>? TaskViewModeChanged;
    internal event Action<nint>? TaskViewKeyboardWindowChanged;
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
        _windowClosedSubscription = _events.Subscribe<WindowClosed>(OnWindowClosed);
    }

    public bool Start(bool replaceAltTab)
    {
        if (_disposed) return false;

        SetAltTabEnabled(replaceAltTab);
        _overviewHotkey = GlobalHotkey.TryRegister(
            GlobalHotkey.Modifier.Control | GlobalHotkey.Modifier.Alt | GlobalHotkey.Modifier.NoRepeat,
            (uint)'O',
            exception => _logger.Write(GlazeLogLevel.Error, "Overview", "The overview hotkey failed.", exception));
        if (_overviewHotkey is { } hotkey)
            hotkey.Pressed += OnOverviewHotkeyPressed;
        else
            _logger.Write(GlazeLogLevel.Warning, "Overview", "Ctrl+Alt+O could not be registered.");
        _ = Task.Run(_provider.Warm);
        _ = _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => Invoke(() =>
        {
            if (_session is not null) return;
            EnsureWindow();
            _window?.WarmWallpaper();
        }));
        return true;
    }

    public void SetAltTabEnabled(bool enabled)
    {
        if (_disposed || _altTabEnabled == enabled) return;

        if (enabled && !_keyboardHookReady)
        {
            _keyboardHookReady = _interceptor.Start();
            if (!_keyboardHookReady)
            {
                _logger.Write(GlazeLogLevel.Warning, "AltTab",
                    "The Alt+Tab hook was not installed; the system window switcher stays in place.");
                return;
            }
        }

        _altTabEnabled = enabled;
        _interceptor.SetEnabled(enabled && !_editingDesktop);
        if (!enabled && !_persistentOverview)
            RunOnUi(() => Cancel());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _overviewHotkey?.Dispose();
        _overviewHotkey = null;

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
        _windowClosedSubscription.Dispose();

        EndSession(null);
        _window?.Close();
        _window = null;
    }

    private void OnSwitchStarted(bool backwards) => RunOnUi(() =>
    {
        if (_persistentOverview && _committingSession is null)
            EndSession(null, resetHook: false);
        BeginSwitch(backwards);
    });

    private void OnOverviewHotkeyPressed(object? sender, EventArgs args) => ToggleTaskView();

    internal void ToggleTaskView() => RunOnUi(() =>
    {
        if (_disposed || _editingDesktop || _committingSession is not null)
            return;

        if (_persistentOverview)
            Cancel();
        else if (_session is null)
            BeginSwitch(backwards: false, persistent: true);
    });

    private void OnMoveRequested(int delta) => RunOnUi(() => MoveDirection(delta, vertical: false));

    internal void NavigateTaskView(int direction) => RunOnUi(() =>
    {
        if (_persistentOverview && _panelRevealed && !_editingDesktop && _desktopSwitch is null)
            OnTabRequested(direction);
    });

    private void OnTabRequested(int direction) => RunOnUi(() =>
    {
        if (_panelRevealed && _window is { } window && _session is { } session && session != _committingSession)
        {
            if (_persistentOverview && window.NavigateDesktopTab(session.SelectedIndex, direction)) return;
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

    private void OnMoveRowRequested(int delta) => RunOnUi(() => MoveDirection(delta, vertical: true));

    private void MoveDirection(int delta, bool vertical)
    {
        if (_session is not { } session || session == _committingSession) return;
        if (!_panelRevealed || _window is not { } window)
        {
            MoveSelection(delta);
            return;
        }

        var next = window.GetDirectionalSelection(session.SelectedIndex, delta, vertical);
        if (session.Select(next) || window.HasDesktopSelection) window.SetSelection(next);
    }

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

    private void BeginSwitch(bool backwards, bool persistent = false)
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
        _session = new WindowSwitchSession(windows, (long)foreground, backwards, advanceFromForeground: !persistent);
        PanelSwitchStarted?.Invoke();

        _hidden.Clear();
        _panelRevealed = false;

        _monitor = monitor;

        _persistentOverview = persistent;
        if (persistent)
        {
            try
            {
                TaskViewModeChanged?.Invoke(true);
                RevealPanel();
                if (!_panelRevealed) EndSession(null);
            }
            catch
            {
                if (_session is not null) EndSession(null);
                throw;
            }
            return;
        }

        _guardTimer.Start();
        var delay = Math.Max(QuickTapThresholdMilliseconds, _settings.GetSettings().AltTabPanelDelayMs);
        _showTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _showTimer.Start();
    }

    private void RevealPanel()
    {
        if (_session is not { } session || _panelRevealed || _committingSession is not null ||
            (!_persistentOverview && !OverlayWindow.IsAltKeyDown()))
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
            _window!.ShowHints = _settings.GetSettings().OverviewHints;
            _panelRevealed = _window.ShowOverview(session.Items, session.SelectedIndex, monitor,
                !_persistentOverview && HasCompactDesktopStrip?.Invoke(monitor) == true, persistent: _persistentOverview);
            if (_panelRevealed)
            {
                SetOverviewChromeVisible(true);
                var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window!);
                KeepPanelsAbove?.Invoke(hwnd);
                _window.UpdateDesktopPanelLayout();
                if (_persistentOverview)
                {
                    TaskViewKeyboardWindowChanged?.Invoke(hwnd);
                }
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
        if (keyboard)
        {
            for (var wait = 0; wait < 6 && OverlayWindow.IsAltKeyDown(); wait++)
            {
                await Task.Delay(16);
                if (_disposed || _session != session || _committingSession != session) return;
            }
        }

        var selected = session.Selected;
        var restore = _panelRevealed || (selected is not null && _hidden.Contains(selected)) ||
            restoreMinimized || _settings.GetSettings().AltTabRestoreMinimized;
        var foreground = _sourceForeground;
        var version = _activationVersion;
        _showTimer.Stop();
        var origin = selected is not null && _panelRevealed && !_themes.ReduceMotion
            ? _window?.GetSelectionBounds(session.SelectedIndex, previewOnly: true) : null;
        var overview = _panelRevealed && _window is { } window
            ? WinRT.Interop.WindowNative.GetWindowHandle(window) : 0;
        var canActivate = !keyboard || !OverlayWindow.IsAltKeyDown();
        var handedOff = false;
        bool IsCurrentCommit() => !_disposed && _session == session &&
            _committingSession == session && version == _activationVersion;

        void HandOff()
        {
            if (handedOff || !IsCurrentCommit()) return;
            handedOff = true;
            if (selected is not null && canActivate && overview != 0 &&
                !ApplicationActivationService.IsForeground(selected) && CanAttemptActivation(foreground, overview))
            {
                BeginPanelDismissal();
                if (keyboard) ApplicationActivationService.CloseKeyboardMenu(foreground);
                if (_window?.AcquireCommitFocus() == true)
                    _ = ApplicationActivationService.Activate(selected, restore);
            }

            EndSession(selected, resetHook);
        }

        if (canActivate && selected is not null && origin is { } bounds && overview != 0 &&
            _window is { } animationHost &&
            (ApplicationActivationService.IsForeground(selected) || CanAttemptActivation(foreground, overview)))
        {
            try
            {
                animationHost.BeginWindowRevealPreparation();
                var ready = await LandAnimatedSelectionAsync(selected, restore, foreground, overview,
                    session, version, keyboard, selected.IsMinimized || _hidden.Contains(selected));
                if (ready && IsCurrentCommit())
                {
                    await animationHost.RevealSelectedWindowAsync(bounds,
                        () => IsCurrentCommit() && ApplicationActivationService.IsForeground(selected));
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                _logger.Write(GlazeLogLevel.Warning, "AltTab", "Could not reveal the selected window.", exception);
            }
            finally
            {
                if (IsCurrentCommit())
                {
                    var activated = ApplicationActivationService.IsForeground(selected);
                    if (activated) _recent.Touch(selected.Handle);
                    EndSession(selected, resetHook);
                    FinishPanelActivation(activated);
                }
            }
            return;
        }

        if (!handedOff && !IsCurrentCommit()) return;
        HandOff();
        if (selected is null || version != _activationVersion)
        {
            return;
        }

        uint? confirmedInput = null;
        if (keyboard && canActivate)
        {
            ApplicationActivationService.CloseKeyboardMenu(foreground);
        }

        if (ApplicationActivationService.IsForeground(selected) ||
            (canActivate && CanAttemptActivation(foreground, overview) &&
             ApplicationActivationService.Activate(selected, restore)))
        {
            confirmedInput = ApplicationActivationService.ReadInputStamp();
            if (version != _activationVersion || _disposed) return;
            if (ApplicationActivationService.IsForeground(selected))
            {
                CompleteActivation(selected, foreground, overview, version, confirmedInput);
                return;
            }
        }

        if (confirmedInput.HasValue && !CanRecoverActivation(foreground, overview, confirmedInput))
        {
            FinishPanelActivation(succeeded: false);
            return;
        }

        _ = RetryActivationAsync(selected, restore, foreground, overview, version, attempt: 0, keyboard);
    }

    private async Task<bool> LandAnimatedSelectionAsync(SwitchableWindow selected, bool restore,
        nint foreground, nint overview, WindowSwitchSession session, int version, bool keyboard, bool wasMinimized)
    {
        BeginPanelDismissal();
        if (!ApplicationActivationService.IsForeground(selected) && CanAttemptActivation(foreground, overview))
        {
            if (keyboard) ApplicationActivationService.CloseKeyboardMenu(foreground);
            if (_window?.AcquireCommitFocus() == true || CanAttemptActivation(foreground, overview))
                _ = ApplicationActivationService.Activate(selected, restore);
        }

        var input = ApplicationActivationService.ReadInputStamp();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var stability = new WindowLandingStability(wasMinimized);
        var retried = false;
        while (!_disposed && version == _activationVersion && _session == session)
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            var active = ApplicationActivationService.IsForeground(selected);
            if (stability.CanReveal(active, elapsed))
            {
                return active;
            }

            if (!active && !CanRecoverActivation(foreground, overview, input)) return false;

            if (!active && !retried && elapsed.TotalMilliseconds >= (wasMinimized ? 150 : 72))
            {
                retried = true;
                _ = ApplicationActivationService.Activate(selected, restore, retry: true);
            }

            await Task.Delay(20);
        }
        return false;
    }

    private static bool CanAttemptActivation(nint sourceForeground, nint overview)
    {
        _ = OverlayWindow.TryGetForegroundWindow(out var active, out _);
        return WindowActivationHandoff.CanClaimForeground(active, sourceForeground, overview);
    }

    private static bool CanRecoverActivation(nint sourceForeground, nint overview, uint? inputStamp)
    {
        _ = OverlayWindow.TryGetForegroundWindow(out var active, out _);
        return WindowActivationHandoff.CanRecoverForeground(
            active, sourceForeground, overview, inputStamp, ApplicationActivationService.ReadInputStamp());
    }

    private void CompleteActivation(SwitchableWindow target, nint source, nint overview, int version, uint? inputStamp)
    {
        _recent.Touch(target.Handle);
        FinishPanelActivation(succeeded: true);
        if (inputStamp is not null)
            _ = ObserveSettlingAsync(target, source, overview, version, inputStamp);
    }

    private async Task ObserveSettlingAsync(SwitchableWindow target, nint source, nint overview, int version, uint? inputStamp)
    {
        // A foreground request may appear successful until the OS finishes separating input queues
        // or an app has completed its own activation. Recover at most once and never after new input.
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 900)
        {
            await Task.Delay(45);
            if (_disposed || version != _activationVersion || ApplicationActivationService.ReadInputStamp() != inputStamp)
                return;
            if (ApplicationActivationService.IsForeground(target)) continue;
            if (CanRecoverActivation(source, overview, inputStamp))
            {
                _logger.Write(GlazeLogLevel.Information, "AltTab", "Foreground returned to the origin during handoff; retrying.");
                _ = ApplicationActivationService.Activate(target, restoreMinimized: false, retry: true);
            }
            return;
        }
    }

    private async Task RetryActivationAsync(
        SwitchableWindow selected, bool restore, nint foreground, nint overview, int version, int attempt, bool keyboard)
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
                CompleteActivation(selected, foreground, overview, version, ApplicationActivationService.ReadInputStamp());
                return;
            }

            if (!CanAttemptActivation(foreground, overview))
            {
                FinishPanelActivation(succeeded: false);
                return;
            }

            if (keyboard && OverlayWindow.IsAltKeyDown())
            {
                if (attempt < 8)
                {
                    _ = RetryActivationAsync(selected, restore, foreground, overview, version, attempt + 1, keyboard);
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

            if (ApplicationActivationService.Activate(selected, restore, retry: attempt > 0 || !keyboard,
                useShellFallback: attempt == 3))
            {
                CompleteActivation(selected, foreground, overview, version, ApplicationActivationService.ReadInputStamp());
            }
            else if (attempt < 5)
            {
                _ = RetryActivationAsync(selected, restore, foreground, overview, version, attempt + 1, keyboard);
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

    internal void ReleaseOverviewForPanels()
    {
        if (_session is not null || _panelActivationPending) EndSession(null);
    }

    private void Cancel() => EndSession(null);

    private void EndSession(SwitchableWindow? selected, bool resetHook = true, bool desktopSwitched = false)
    {
        var hadSession = _session is not null;
        var wasTaskView = _persistentOverview;
        var dismissPanels = selected is not null || desktopSwitched;
        _showTimer.Stop();
        _guardTimer.Stop();
        _session = null;
        _closingWindows.Clear();
        _persistentOverview = false;
        if (wasTaskView) TaskViewKeyboardWindowChanged?.Invoke(0);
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
            if (dismissPanels)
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
                _window?.HideOverview(animate: !dismissPanels && !wasTaskView);
            }
            finally
            {
                SetOverviewChromeVisible(false);
                if (wasTaskView) TaskViewModeChanged?.Invoke(false);
            }
        }
        else if (wasTaskView)
        {
            TaskViewModeChanged?.Invoke(false);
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
        if (_window?.HasDesktopSelection != true && _session?.Selected is { } selected)
            CloseOverviewWindow(selected);
    }

    private void CloseOverviewWindow(SwitchableWindow window)
    {
        if (!_panelRevealed || _editingDesktop || _desktopSwitch is not null ||
            _session is not { } session || session == _committingSession || !session.Items.Contains(window))
        {
            return;
        }

        if (_hidden.Remove(window)) ApplicationActivationService.Restore(window);

        if (ApplicationActivationService.Close(window))
            _closingWindows[window.Handle] = window;
        else
            _window?.ShowWindowCloseFailure();
    }

    private void OnWindowClosed(WindowClosed closed)
    {
        if (!long.TryParse(closed.Window.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle))
            return;

        RunOnUi(() =>
        {
            if (_session is not { } session || session == _committingSession ||
                !_closingWindows.Remove(handle, out var window) || !session.Remove(window))
                return;

            if (_panelRevealed) _window?.Refresh(session.Items, session.SelectedIndex);
        });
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
            RunOnUi(() => _recent.ObserveForeground(handle, window.ProcessId));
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
    internal Func<string, global::Windows.UI.Color?>? GetAttachedBarFill { get; set; }
    internal Func<string, OverviewPanelPalette?>? GetAttachedBarPalette { get; set; }
    internal Func<bool>? IsPointerOverDockPreview { get; set; }
    internal Func<double, double, Guid?>? FindTopBarDesktop { get; set; }
    internal Action<Guid?>? HighlightTopBarDesktop { get; set; }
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
                for (var attempt = 0; attempt < 24; attempt++)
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
                EndSession(null, desktopSwitched: true);
                try
                {
                    DesktopChanged?.Invoke(id, name);
                }
                finally
                {
                    FinishPanelActivation(succeeded: true);
                }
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
        window.ItemCloseRequested += CloseOverviewWindow;
        window.PersistentCloseRequested += CloseSelected;
        window.PersistentDismissRequested += Cancel;
        window.PersistentSelectRequested += () => Commit(restoreMinimized: true);
        window.PersistentTabRequested = NavigateTaskView;
        window.GetAttachedBarFill = GetAttachedBarFill;
        window.GetAttachedBarPalette = GetAttachedBarPalette;
        window.IsPointerOverDockPreview = IsPointerOverDockPreview;
        window.PersistentMoveRequested += MoveDirection;
        window.Activated += (_, args) =>
        {
            if (args.WindowActivationState != Microsoft.UI.Xaml.WindowActivationState.Deactivated ||
                !_persistentOverview || _session is not { } deactivatedSession) return;

            _ = _dispatcher.TryEnqueue(() => Invoke(() =>
            {
                if (_session == deactivatedSession && _persistentOverview && _panelRevealed &&
                    !_editingDesktop && _committingSession is null && _desktopSwitch is null &&
                    OverlayWindow.TryGetForegroundWindow(out var foreground, out uint _) &&
                    foreground != WinRT.Interop.WindowNative.GetWindowHandle(window))
                {
                    Cancel();
                }
            }));
        };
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
        window.HighlightTopBarDesktop = HighlightTopBarDesktop;
        window.CanMovePreviewToDesktop = () => _settings.GetSettings().OverviewDesktopDrag;
        window.MovePreviewToDesktop = (index, target) =>
        {
            if (!_settings.GetSettings().OverviewDesktopDrag || _session is not { } session ||
                index < 0 || index >= session.Items.Count) return false;
            var item = session.Items[index];
            if (!VirtualDesktopStrip.MatchesWindowProcess((nint)item.Handle, item.ProcessId)) return false;

            var desktop = target.Desktop;
            var desktops = VirtualDesktopStrip.Read();
            if (target.Create)
            {
                if (VirtualDesktopStrip.ResolveEdgeTarget(desktops, target.EdgeDirection) != (desktop, true) ||
                    !VirtualDesktopStrip.TryInsert(desktop, after: target.EdgeDirection > 0, out desktop)) return false;
            }
            else if (!desktops.Any(slot => !slot.IsCurrent && slot.Id == desktop))
            {
                return false;
            }

            if (!VirtualDesktopStrip.MatchesWindowProcess((nint)item.Handle, item.ProcessId) ||
                !VirtualDesktopStrip.TryTransferWindow((nint)item.Handle, desktop))
            {
                if (target.Create)
                {
                    _ = VirtualDesktopStrip.TryRemove(desktop);
                    DesktopListChanged?.Invoke();
                }
                return false;
            }
            _hidden.Remove(item);
            session.Select(index);
            session.RemoveSelected();
            // Alt+Tab may already be waiting for mouse-up. A successful drop
            // must not activate (or restore) the now-selected next window.
            if (!_persistentOverview)
            {
                _deferredKeyboardCommit = null;
                EndSession(null);
            }
            else window.RefreshAfterDesktopEdit(session.Items, session.SelectedIndex);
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
        if (_persistentOverview) TaskViewKeyboardWindowChanged?.Invoke(0);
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
                _interceptor.SetEnabled(_altTabEnabled);
                if (_session is { } session && (_persistentOverview || OverlayWindow.IsAltKeyDown()) && _monitor is not null)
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
                        if (_persistentOverview)
                            TaskViewKeyboardWindowChanged?.Invoke(WinRT.Interop.WindowNative.GetWindowHandle(window));
                        else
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
