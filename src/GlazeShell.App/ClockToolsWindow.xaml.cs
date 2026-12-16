using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using GlazeShell.App.Theming;
using GlazeShell.Core.Clock;
using GlazeShell.Core.Configuration;
using GlazeShell.Core.Display;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.System;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;

namespace GlazeShell.App;

public sealed partial class ClockToolsWindow : Window
{
    private const int WidthDips = 366;
    private const int HeightDips = 395;

    private const int OffscreenX = -30000;
    private const int OffscreenY = -30000;

    private const int PreloadMilliseconds = 320;

    private readonly ThemeApplicator _themes;
    private readonly AdaptivePopupHeight _adaptiveHeight;
    private bool _closed;
    private bool _presented;
    private GlazeShell.Core.Theming.GlassBackdrop? _backdropSample;
    private int _preparedWidth = 1;
    private int _preparedHeight = 1;
    private readonly uint _ownProcessId = (uint)Environment.ProcessId;
    private long _shownAtTick;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _dismissTimer;
    private PanelBackdrop? _backdrop;
    private (int Transparency, global::Windows.UI.Color Tint) _backdropKey;
    private readonly AnchoredPanelState _anchor = new();
    private Task? _preparation;
    private nint _returnFocus;
    public bool IsPresented => _presented;

    internal bool IsOpenOrOpening => _anchor.WantsOpen;

    public ClockToolsWindow(ThemeApplicator themes)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        InitializeComponent();
        _adaptiveHeight = new AdaptivePopupHeight(this, AdaptiveContent, Root.Padding, () => _themes.ReduceMotion);
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _backdrop = _themes.CreatePanelBackdrop(PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true) as PanelBackdrop;
        SystemBackdrop = _backdrop;
        _backdropKey = _themes.GetTopBarMaterialKey();

        Root.Loaded += (_, _) => ApplyBackdropPalette();

        _dismissTimer = DispatcherQueue.CreateTimer();
        _dismissTimer.Interval = TimeSpan.FromMilliseconds(120);
        _dismissTimer.Tick += (_, _) => DismissIfDeactivated();

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromMilliseconds(500);
        _clock.Tick += (_, _) => TickClock();

        var dataPath = UserDataPaths.GetRootDirectory(GlazeShellConfiguration.CreateDefault());
        _store = new ClockStateStore(dataPath);
        (_state, _readOnly) = _store.Load();
        SelectPage(0);
        RenderAlarms();
        if (_readOnly) SetStatus("Не удалось прочитать данные часов. Исходный файл сохранён.");
        TickClock();

        Closed += (_, _) =>
        {
            _closed = true;
            _dismissTimer?.Stop();
            _clock.Stop();
            if (_notifications is { } notifications)
            {
                notifications.NotificationInvoked -= OnNotificationInvoked;
                try { notifications.Unregister(); }
                catch (Exception exception) when (IsNotificationFailure(exception)) { }
            }
        };
    }
    public void RefreshBackdrop()
    {
        if (_closed)
        {
            return;
        }

        ApplyBackdropPalette();
        var key = _themes.GetTopBarMaterialKey();
        if (_backdropKey == key) return;
        _backdropKey = key;

        _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.TopBar, materialChanged: QueueBackdropPalette, bindClientBrushFirst: true);
        ApplyBackdropPalette();
    }

    private void QueueBackdropPalette() => _ = DispatcherQueue.TryEnqueue(ApplyBackdropPalette);

    private void ApplyBackdropPalette()
    {
        if (!_closed) _themes.ApplyFromSettings(Root, Root, PanelSurface.Popup, _backdropSample,
            popupGlassAvailable: _backdrop?.HasGlass == true);
    }

    public Task PrepareAsync(double scale) =>
        _closed ? Task.CompletedTask : _preparation ??= PrepareCoreAsync(scale);

    private async Task PrepareCoreAsync(double scale)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(hwnd, useRedirectionBitmap: true);
        OverlayWindow.UseRoundedCorners(hwnd);
        OverlayWindow.SetNonActivating(hwnd, true);

        _preparedWidth = Math.Max(1, (int)Math.Round(WidthDips * scale));
        _preparedHeight = Math.Max(1, (int)Math.Round(HeightDips * scale));

        AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, _preparedWidth, _preparedHeight));
        AppWindow.Show();
        OverlayWindow.ShowWithoutActivation(hwnd);

        await Task.Delay(PreloadMilliseconds);
    }
    public void ClosePanel(bool immediate = false, bool restorePreviousFocus = true)
    {
        if (_closed) return;
        _adaptiveHeight.Stop();
        var version = _anchor.BeginClose();
        if (version is null && (!immediate || !_presented)) return;

        _dismissTimer?.Stop();
        if (!_presented)
        {
            return;
        }

        Root.IsHitTestVisible = false;
        TopBarPopupMotion.Hide(Root, immediate || _themes.ReduceMotion, () =>
        {
            if (_closed || _anchor.WantsOpen ||
                (version is { } stamp && !_anchor.IsCurrent(stamp))) return;

            _presented = false;
            ReconcileClock();
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var restoreFocus = restorePreviousFocus && !immediate && OverlayWindow.IsActiveWindow(hwnd) ? _returnFocus : 0;
            _returnFocus = 0;
            AppWindow.MoveAndResize(new RectInt32(OffscreenX, OffscreenY, _preparedWidth, _preparedHeight));
            if (restoreFocus != 0) OverlayWindow.RestoreForegroundWindow(restoreFocus);
        });
    }
    internal int PopupAnchorX { get; private set; }

    public void ShiftBy(int deltaPx, int deltaX = 0)
    {
        if (_closed || (deltaPx == 0 && deltaX == 0) || !_presented)
        {
            return;
        }

        var bounds = AppWindow.Position;
        AppWindow.Move(new PointInt32(bounds.X + deltaX, bounds.Y + deltaPx));
        _adaptiveHeight.RequestMeasure();
    }

    private void DismissIfDeactivated()
    {
        if (_closed || !_presented)
        {
            _dismissTimer?.Stop();
            return;
        }
        if (Environment.TickCount64 - _shownAtTick <= 800)
        {
            return;
        }
        if (OverlayWindow.IsLeftButtonDown() || OverlayWindow.IsRightButtonDown()) return;

        if (!OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId))
        {
            return;
        }

        var panelHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (hwnd == panelHwnd || processId == _ownProcessId)
        {
            return;
        }
        ClosePanel();
    }
    public async Task ShowNearIconAsync(int iconX, int popupTop, int screenLeft, int screenWidth, double scale)
    {
        if (_closed || _anchor.BeginOpen() is not { } version)
        {
            return;
        }

        await PrepareAsync(scale);
        if (_closed || !_anchor.IsCurrent(version))
        {
            return;
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!_presented && OverlayWindow.TryGetForegroundWindow(out var foreground, out _) && foreground != hwnd)
            _returnFocus = foreground;

        var width = (int)Math.Round(WidthDips * scale);
        var margin = (int)Math.Round(8 * scale);
        var x = Math.Clamp(iconX - (width / 2), screenLeft + margin,
            Math.Max(screenLeft + margin, screenLeft + screenWidth - width - margin));
        var height = _adaptiveHeight.InitialHeight(width, x, popupTop, scale);
        if (!_presented && _themes.TransparencyEnabled && !_themes.HighContrast)
            _backdropSample = GlazeShell.Windows.SystemStatus.ScreenLuminance.Sample(x, popupTop, width, height);
        PopupAnchorX = x;
        AppWindow.MoveAndResize(new RectInt32(x, popupTop, width, height));
        _preparedWidth = Math.Max(1, width);
        _preparedHeight = Math.Max(1, height);
        Root.IsHitTestVisible = true;
        _presented = true;
        _adaptiveHeight.Start();
        TopBarPopupMotion.Show(Root, _themes.ReduceMotion);
        _shownAtTick = Environment.TickCount64;
        Activate();
        OverlayWindow.ActivateForInput(hwnd);
        _dismissTimer?.Start();
        ApplyBackdropPalette();

        TickClock();
    }

    private readonly DispatcherQueueTimer _clock;
    private readonly ClockStateStore _store;
    private readonly bool _readOnly;
    private readonly Stopwatch _stopwatch = new();
    private ClockState _state;
    private TimeSpan _lapOrigin;
    private int _lapCount;
    private int _page;
    private bool _notifyUnavailable;
    private AppNotificationManager? _notifications;

    private void OnClose(object sender, RoutedEventArgs e) => ClosePanel();

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        ClosePanel();
    }

    private void OnTimerTab(object sender, RoutedEventArgs e) => SelectPage(0);
    private void OnAlarmTab(object sender, RoutedEventArgs e) => SelectPage(1);
    private void OnStopwatchTab(object sender, RoutedEventArgs e) => SelectPage(2);

    private void SelectPage(int page)
    {
        _page = page;
        TimerPage.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        AlarmPage.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        StopwatchPage.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
        SetTab(TimerTab, page == 0);
        SetTab(AlarmTab, page == 1);
        SetTab(StopwatchTab, page == 2);
        RenderClock(DateTimeOffset.UtcNow);
        ReconcileClock();
    }

    private void SetTab(Button button, bool selected)
    {
        button.Background = Brush(selected ? "GlazePopoverSelected" : "GlazePopoverElevated");
        AutomationProperties.SetItemStatus(button, selected ? "Выбрано" : string.Empty);
    }

    private Brush Brush(string key) => (Brush)Root.Resources[key];

    private void SetStatus(string? text)
    {
        StatusText.Text = text ?? string.Empty;
        StatusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool TryCommit(ClockState state)
    {
        if (_readOnly) return false;
        try
        {
            _store.Save(state);
            _state = state;
            SetStatus(null);
            return true;
        }
        catch (PersistenceException)
        {
            SetStatus("Не удалось сохранить данные часов.");
            return false;
        }
    }

    private void ReconcileClock()
    {
        var shouldRun = !_closed && (_state.TimerEnd is not null || _state.Alarms.Length > 0 ||
            (_presented && _page == 2 && _stopwatch.IsRunning));
        var interval = TimeSpan.FromMilliseconds(500);
        if (_presented && _page == 2 && _stopwatch.IsRunning)
            interval = TimeSpan.FromMilliseconds(100);
        else if (!_presented || _page != 0 || _state.TimerEnd is null)
        {
            var nextDue = _state.TimerEnd ?? DateTimeOffset.MaxValue;
            foreach (var alarm in _state.Alarms)
                if (alarm.DueAt < nextDue) nextDue = alarm.DueAt;
            var untilDue = (nextDue - DateTimeOffset.UtcNow).TotalSeconds;
            // Keep idle alarms cheap; revisit within 30 seconds if Windows time was adjusted.
            interval = TimeSpan.FromSeconds(Math.Clamp(Math.Ceiling(untilDue - 1), 0.5, 30));
        }
        if (!shouldRun)
        {
            _clock.Stop();
            return;
        }

        if (_clock.IsRunning && _clock.Interval == interval) return;
        _clock.Stop();
        _clock.Interval = interval;
        _clock.Start();
    }

    private void TickClock()
    {
        var now = DateTimeOffset.UtcNow;
        if (_state.TimerEnd is { } end && end <= now || _state.Alarms.Any(alarm => alarm.DueAt <= now))
        {
            var (state, timer, alarms) = _state.CollectDue(now, TimeZoneInfo.Local);
            var saved = TryCommit(state);
            if (!saved) _state = state;
            var summary = timer ? "Время таймера вышло" : "Будильник";
            var details = string.Join(" · ", alarms.Select(alarm => alarm.Name));
            if (details.Length > 160) details = details[..157] + "…";
            var status = details.Length == 0 ? summary : $"{summary}: {details}";
            SetStatus(saved ? status : $"{status}. Состояние не сохранено.");
            RenderAlarms();
            NotifyUser(summary, details);
        }
        if (_presented) RenderClock(now);
        ReconcileClock();
    }

    private void RenderClock(DateTimeOffset now)
    {
        var running = _state.TimerEnd is not null;
        var paused = _state.TimerPausedTicks is not null;
        var remaining = _state.TimerEnd is { } end ? end - now : TimeSpan.FromTicks(_state.TimerPausedTicks ?? 0);
        if (_page == 0)
        {
            var timerText = FormatDuration(TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling(remaining.TotalSeconds))));
            if (TimerDisplay.Text != timerText) TimerDisplay.Text = timerText;
        }
        TimerInput.IsEnabled = !_readOnly && !running && !paused;
        TimerAction.IsEnabled = !_readOnly;
        TimerAction.Content = running ? "Пауза" : paused ? "Продолжить" : "Запустить";
        TimerReset.IsEnabled = !_readOnly && (running || paused);
        AlarmAdd.IsEnabled = !_readOnly && _state.Alarms.Length < ClockState.AlarmLimit;

        if (_page == 2)
        {
            var elapsed = _stopwatch.Elapsed;
            StopwatchDisplay.Text = $"{FormatDuration(elapsed)}.{elapsed.Milliseconds / 100}";
        }
        StopwatchAction.Content = _stopwatch.IsRunning ? "Пауза" : _stopwatch.Elapsed > TimeSpan.Zero ? "Продолжить" : "Старт";
        StopwatchLap.IsEnabled = _stopwatch.IsRunning;
    }

    private static string FormatDuration(TimeSpan value) =>
        string.Create(CultureInfo.InvariantCulture, $"{(long)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}");

    private void OnTimerAction(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow;
        if (_state.TimerEnd is { } end)
        {
            var remaining = end - now;
            if (remaining <= TimeSpan.Zero)
            {
                TickClock();
                return;
            }
            TryCommit(_state with { TimerEnd = null, TimerPausedTicks = Math.Min(remaining.Ticks, ClockState.MaximumTimer.Ticks) });
        }
        else
        {
            var duration = TimeSpan.Zero;
            if (_state.TimerPausedTicks is { } paused) duration = TimeSpan.FromTicks(paused);
            else if (!TryParseDuration(TimerInput.Text, out duration))
            {
                SetStatus("Введите время от 1 секунды до 24 часов. Например: 05:00 или 01:15:00.");
                return;
            }
            TryCommit(_state with { TimerEnd = now + duration, TimerPausedTicks = null });
        }
        TickClock();
    }

    private static bool TryParseDuration(string text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;
        var parts = text.Trim().Split(':');
        if (parts.Length is < 2 or > 3) return false;
        Span<int> fields = stackalloc int[3] { 0, 0, 0 };
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out fields[3 - parts.Length + index]))
                return false;
        }
        if (fields[0] > 24 || fields[1] > 59 || fields[2] > 59) return false;
        duration = new TimeSpan(fields[0], fields[1], fields[2]);
        return duration > TimeSpan.Zero && duration <= ClockState.MaximumTimer;
    }

    private void OnTimerReset(object sender, RoutedEventArgs e)
    {
        TryCommit(_state with { TimerEnd = null, TimerPausedTicks = null });
        TickClock();
    }

    private void OnAlarmAdd(object sender, RoutedEventArgs e)
    {
        if (_state.Alarms.Length >= ClockState.AlarmLimit) return;
        if (!TimeOnly.TryParseExact(AlarmTime.Text.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
        {
            SetStatus("Введите время будильника в формате чч:мм, например 07:30.");
            return;
        }

        var name = AlarmName.Text.Trim();
        if (name.Length == 0) name = "Будильник";
        var alarm = new ClockAlarm(Guid.NewGuid(), name, time.Hour, time.Minute, AlarmRepeat.IsChecked == true,
            ClockState.NextAlarm(DateTimeOffset.UtcNow, TimeZoneInfo.Local, time.Hour, time.Minute));
        if (!TryCommit(_state with { Alarms = [.. _state.Alarms, alarm] })) return;
        AlarmName.Text = string.Empty;
        RenderAlarms();
        TickClock();
    }

    private void RenderAlarms()
    {
        AlarmList.Children.Clear();
        if (_state.Alarms.Length == 0)
        {
            AlarmList.Children.Add(new TextBlock
            {
                Text = "Нет запланированных будильников",
                Foreground = Brush("GlazePopoverSecondary"),
            });
            return;
        }

        foreach (var alarm in _state.Alarms.OrderBy(alarm => alarm.DueAt))
        {
            var next = TimeZoneInfo.ConvertTime(alarm.DueAt, TimeZoneInfo.Local);
            var time = next.ToString("dd.MM · HH:mm", CultureInfo.InvariantCulture);
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock
            {
                Text = alarm.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Brush("GlazePopoverPrimary"),
            });
            info.Children.Add(new TextBlock
            {
                Text = alarm.Repeat ? $"{time} · ежедневно" : time,
                FontSize = 11, Foreground = Brush("GlazePopoverSecondary"),
            });
            var delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 14 },
                Foreground = Brush("GlazePopoverPrimary"),
                Background = Brush("GlazePopoverElevated"),
                IsEnabled = !_readOnly,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(delete, $"Удалить будильник {alarm.Name}");
            delete.Click += (_, _) =>
            {
                if (!TryCommit(_state with { Alarms = [.. _state.Alarms.Where(item => item.Id != alarm.Id)] })) return;
                RenderAlarms();
                TickClock();
            };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(delete, 1);
            row.Children.Add(info);
            row.Children.Add(delete);
            AlarmList.Children.Add(new Border
            {
                Child = row, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 7, 7, 7),
                Background = Brush("GlazePopoverCard"),
            });
        }
    }

    private void OnStopwatchAction(object sender, RoutedEventArgs e)
    {
        if (_stopwatch.IsRunning) _stopwatch.Stop();
        else _stopwatch.Start();
        TickClock();
    }

    private void OnStopwatchLap(object sender, RoutedEventArgs e)
    {
        if (!_stopwatch.IsRunning) return;
        var elapsed = _stopwatch.Elapsed;
        var lap = elapsed - _lapOrigin;
        _lapOrigin = elapsed;
        _lapCount++;
        LapList.Children.Insert(0, new TextBlock
        {
            Text = $"Круг {_lapCount}   {FormatDuration(lap)}.{lap.Milliseconds / 10:00}",
            Foreground = Brush("GlazePopoverPrimary"),
        });
        if (LapList.Children.Count > 40) LapList.Children.RemoveAt(LapList.Children.Count - 1);
    }

    private void OnStopwatchReset(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        _lapCount = 0;
        _lapOrigin = TimeSpan.Zero;
        LapList.Children.Clear();
        TickClock();
    }

    private void NotifyUser(string title, string details)
    {
        try
        {
            if (!_notifyUnavailable)
            {
                if (_notifications is null)
                {
                    var manager = AppNotificationManager.Default;
                    manager.NotificationInvoked += OnNotificationInvoked;
                    try { manager.Register(); }
                    catch (Exception exception) when (IsNotificationFailure(exception))
                    {
                        manager.NotificationInvoked -= OnNotificationInvoked;
                        throw;
                    }
                    _notifications = manager;
                }
                var builder = new AppNotificationBuilder().AddText(title);
                if (details.Length > 0) builder.AddText(details);
                var notification = builder.BuildNotification();
                notification.Expiration = DateTimeOffset.UtcNow.AddMinutes(10);
                _notifications.Show(notification);
                if (notification.Id != 0) return;
            }
            _notifyUnavailable = true;
        }
        catch (Exception exception) when (IsNotificationFailure(exception))
        {
            _notifyUnavailable = true;
        }

        _ = MessageBeep(0x00000030);
    }

    private static void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        // Notification is informational; never steal focus from the currently active app.
    }

    private static bool IsNotificationFailure(Exception exception) =>
        exception is COMException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException;

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);
}
