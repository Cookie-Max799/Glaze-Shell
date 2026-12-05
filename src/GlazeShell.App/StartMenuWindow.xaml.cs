using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using MonitorInfo = GlazeShell.Core.Models.MonitorInfo;
using StartMenuPosition = GlazeShell.Core.Models.StartMenuPosition;
using GlazeShell.Core.Settings;
using GlazeShell.Windows.DisplayManagement;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace GlazeShell.App;

public sealed partial class StartMenuWindow : Window
{
    private const int WidthDips = 520;
    private const int TileIconDips = 32;

    private const int HeightDips = 580;
    private const int MinimumWidthDips = 380;
    private const int MinimumHeightDips = 300;

    /// <summary>Минимальный отступ сверху и снизу от рабочей области.</summary>
    private const int ScreenMarginDips = 14;
    private const int BottomInsetDips = 136;
    private const int DragThresholdPixels = 4;

    private const double SlideInMilliseconds = 200;
    private const double SlideOutMilliseconds = 145;
    private const double ResetMilliseconds = 385;
    private const int ContentRiseDips = 10;
    private const int ContentFallDips = 6;
    private const double ContentStartScale = 0.965;
    private const double ContentEndScale = 0.98;

    private readonly ThemeApplicator _themes;
    private readonly IMonitorManager _monitors;
    private readonly ISettingsManager _settings;
    private readonly Func<bool> _isOverDockStartTile;
    private readonly IDisposable _settingsChanged;
    private readonly List<StartMenuItemViewModel> _items = [];
    private readonly UiFrameLoop _animation;
    private readonly UiFrameLoop _resetMotion;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideWatch;
    private readonly Stopwatch _watch = new();

    private nint _hwnd;
    private RectInt32 _shownBounds;
    private RectInt32 _resetFrom;
    private RectInt32 _resetTarget;
    private long _resetStarted;
    private double _resetTargetScale;
    private bool _slidingIn;
    private bool _closing;
    private volatile bool _closed;
    private bool _animating;
    private bool _pointerDown;
    private double _backgroundFrom;
    private System.Numerics.Vector3 _translationFrom;
    private double _scaleFrom;
    private PanelBackdrop? _backdrop;
    private ContentDialog? _powerDialog;
    private FlyoutBase? _openFlyout;
    private bool _catalogReady;
    private bool _catalogFailed;
    private bool _dragMoved;
    private uint? _dragPointerId;
    private PointInt32 _dragStartCursor;
    private RectInt32 _dragStartBounds;
    private FrameworkElement? _dragHandle;
    private bool _resizeDrag;
    private MonitorInfo? _dragMonitor;
    private IReadOnlyList<MonitorInfo> _dragMonitors = [];

    /// <summary>Нужен повторный проход по подписям: сетку пересобрали.</summary>
    private bool _needsTextRefresh;

    public StartMenuWindow(
        ThemeApplicator themes,
        IMonitorManager monitors,
        ISettingsManager settings,
        IEventManager events,
        Func<bool> isOverDockStartTile)
    {
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _monitors = monitors ?? throw new ArgumentNullException(nameof(monitors));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _isOverDockStartTile = isOverDockStartTile ?? throw new ArgumentNullException(nameof(isOverDockStartTile));
        InitializeComponent();
        AppWindow.IsShownInSwitchers = false;
        Title = "Glaze Shell — Пуск";

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        // Схема подписей читается по фону под панелью, а он известен только после показа
        // и раскладки: до этого ActualWidth ещё нулевой.
        Root.Loaded += (_, _) => _themes.ApplyFromSettings(Root, Root, PanelSurface.StartMenu);
        ApplyBackdrop();

        _settingsChanged = events.Subscribe<SettingsChanged>(_ =>
        {
            _themes.ApplyFromSettings(Root, Root, PanelSurface.StartMenu);
            ApplyBackdrop();
            if (PinnedButton.IsChecked == true)
            {
                ApplyFilter(SearchBox.Text);
            }
        });

        _animation = new UiFrameLoop(DispatcherQueue, RenderAnimation);
        _resetMotion = new UiFrameLoop(DispatcherQueue, RenderResetMotion);
        _outsideWatch = DispatcherQueue.CreateTimer();
        _outsideWatch.Interval = TimeSpan.FromMilliseconds(50);
        _outsideWatch.Tick += (_, _) => CheckOutsideClick();

        // Плитки приложений создаются шаблоном во время раскладки, то есть уже после
        // применения темы. Их подписи берут общие кисти панели, а те к этому моменту
        // могло перекрасить соседнее окно под свой фон. Проход по готовой сетке
        // возвращает подписям схему меню.
        AppsGrid.ContainerContentChanging += (_, args) =>
        {
            if (!args.InRecycleQueue)
            {
                _needsTextRefresh = true;
            }
        };
        AppsGrid.LayoutUpdated += (_, _) =>
        {
            if (!_needsTextRefresh)
            {
                return;
            }

            _needsTextRefresh = false;
            ThemeApplicator.RefreshLocalText(Root);
        };

        Activated += OnActivated;
        Closed += (_, _) =>
        {
            _closed = true;
            MenuVisibilityChanged?.Invoke(this, false);
            _powerDialog?.Hide();
            _animation.Stop();
            StopResetMotion();
            _outsideWatch.Stop();
            _settingsChanged.Dispose();
            _backdrop?.Dispose();
            _backdrop = null;
        };
    }

    internal bool IsClosed => _closed;

    public bool IsShown => !_closed && AppWindow.IsVisible;

    internal bool OwnsWindow(nint hwnd) => !_closed && hwnd != 0 && hwnd == _hwnd;

    internal int IconRequestPixels => Math.Clamp(
        (int)Math.Ceiling(TileIconDips * (_monitors.GetPrimaryMonitor()?.ScaleFactor ?? 1) * 2), 96, 256);

    /// <summary>Заполняет список приложений и сразу применяет текущий поиск.</summary>
    public void SetItems(IReadOnlyList<StartMenuItemViewModel> items)
    {
        _catalogReady = true;
        _catalogFailed = false;
        _items.Clear();
        _items.AddRange(items);
        ApplyFilter(SearchBox.Text);
    }

    internal void SetCatalogFailed()
    {
        _catalogFailed = true;
        ApplyFilter(SearchBox.Text);
    }

    internal void RestoreInput()
    {
        if (IsShown && !_closing && !OverlayWindow.IsActiveWindow(_hwnd))
        {
            _ = OverlayWindow.ActivateForInput(_hwnd);
        }
    }

    public void ShowNearTaskbar()
    {
        if (_closed || (AppWindow.IsVisible && !_closing))
        {
            return;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var useDwmCorners = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: useDwmCorners);
        var placement = _settings.GetSettings().StartMenuPosition;
        var monitor = placement is null ? null : _monitors.GetMonitors().FirstOrDefault(candidate =>
            string.Equals(candidate.DeviceName, placement.MonitorDeviceName, StringComparison.OrdinalIgnoreCase));
        if (monitor is not { IsConnected: true })
        {
            placement = null;
            monitor = _monitors.GetPrimaryMonitor();
        }

        if (monitor is null)
        {
            return;
        }

        var scale = monitor.ScaleFactor;
        var reversing = AppWindow.IsVisible && _closing;
        var previousBounds = _shownBounds;
        _shownBounds = ResolveBounds(monitor, placement);
        _slidingIn = true;
        _closing = false;
        _animation.Stop();

        if (!reversing || _shownBounds != previousBounds)
        {
            AppWindow.MoveAndResize(_shownBounds);
        }
        if (useDwmCorners)
        {
            OverlayWindow.UseRoundedCorners(_hwnd);
        }
        else
        {
            OverlayWindow.ApplyRoundedRegions(_hwnd, [new PixelRect(0, 0, _shownBounds.Width, _shownBounds.Height)], (int)Math.Round(8 * scale));
        }
        _pointerDown = OverlayWindow.IsLeftButtonDown();
        _animating = true;

        if (!reversing)
        {
            if (SearchBox.Text.Length == 0)
            {
                ApplyFilter(string.Empty);
            }
            else
            {
                SearchBox.Text = string.Empty;
            }
        }

        if (!reversing || _themes.ReduceMotion)
        {
            Root.Opacity = _themes.ReduceMotion ? 1 : 0;
            PanelContent.Opacity = 1;
            PanelContent.Translation = _themes.ReduceMotion
                ? System.Numerics.Vector3.Zero
                : new System.Numerics.Vector3(0, ContentRiseDips, 0);
            SetContentScale(_themes.ReduceMotion ? 1 : ContentStartScale);
        }
        CaptureAnimationStart();

        if (!reversing)
        {
            MenuVisibilityChanged?.Invoke(this, true);
        }

        if (!reversing)
        {
            AppWindow.Show();
            Activate();
        }
        if (!OverlayWindow.TryGetForegroundWindow(out var foreground, out _) || foreground != _hwnd)
        {
            _ = OverlayWindow.ActivateForInput(_hwnd);
        }

        SearchBox.Focus(FocusState.Programmatic);
        if (Root.XamlRoot is not null)
        {
            _themes.ApplyFromSettings(Root, Root, PanelSurface.StartMenu);
        }
        _outsideWatch.Start();

        if (_themes.ReduceMotion)
        {
            _animating = false;
            return;
        }

        _watch.Restart();
        _animation.Start();
    }

    private static RectInt32 ResolveBounds(MonitorInfo monitor, StartMenuPosition? placement)
    {
        var area = monitor.WorkingArea ?? monitor.Bounds;
        var scale = monitor.ScaleFactor;
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var width = Math.Max(1, Math.Min((int)Math.Round(Math.Clamp(placement?.WidthDips ?? WidthDips, MinimumWidthDips, 4096) * scale), area.Width - (margin * 2)));
        var height = Math.Max(1, Math.Min((int)Math.Round(Math.Clamp(placement?.HeightDips ?? HeightDips, MinimumHeightDips, 4096) * scale), area.Height - (margin * 2)));
        var x = area.X + margin;
        var y = area.Y + Math.Max(0, area.Height - height - (int)Math.Round(BottomInsetDips * scale));
        if (placement is not null)
        {
            x = area.X + (int)Math.Round(ToFraction(placement.Horizontal) * Math.Max(0, area.Width - width));
            y = area.Y + (int)Math.Round(ToFraction(placement.Vertical) * Math.Max(0, area.Height - height));
        }

        return new RectInt32(x, y, width, height);
    }

    private static double ToFraction(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private void OnResetPositionClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _closing || _dragPointerId is not null || _resetMotion.IsRunning ||
            _monitors.GetPrimaryMonitor() is not { IsConnected: true } monitor)
        {
            return;
        }

        _animation.Stop();
        _animating = false;
        Root.Opacity = PanelContent.Opacity = 1;
        PanelContent.Translation = System.Numerics.Vector3.Zero;
        SetContentScale(1);
        _resetFrom = _shownBounds;
        _resetTarget = ResolveBounds(monitor, null);
        _resetTargetScale = monitor.ScaleFactor;

        var settings = _settings.GetSettings();
        if (settings.StartMenuPosition is not null)
        {
            _settings.SetSettings(UserSettingsEditor.With(settings, clearStartMenuPosition: true));
        }

        if (_themes.ReduceMotion)
        {
            ApplyResetBounds(_resetTarget);
            return;
        }

        ResetPositionButton.BorderBrush = (Brush)Application.Current.Resources["GlazeAccentBrush"];
        ResetPositionButton.BorderThickness = new Thickness(1);
        _resetStarted = Stopwatch.GetTimestamp();
        _resetMotion.Start();
    }

    private void RenderResetMotion()
    {
        var progress = _themes.ReduceMotion ? 1 : UiFrameLoop.Progress(_resetStarted, ResetMilliseconds);
        ResetArrowMotion.X = -4 * Math.Sin(Math.PI * progress);
        var movement = EaseOutCubic(Math.Clamp((progress - 0.1) / 0.9, 0, 1));
        var bounds = progress >= 1 ? _resetTarget : new RectInt32(
            (int)Math.Round(Lerp(_resetFrom.X, _resetTarget.X, movement)),
            (int)Math.Round(Lerp(_resetFrom.Y, _resetTarget.Y, movement)),
            (int)Math.Round(Lerp(_resetFrom.Width, _resetTarget.Width, movement)),
            (int)Math.Round(Lerp(_resetFrom.Height, _resetTarget.Height, movement)));
        ApplyResetBounds(bounds);
        if (progress >= 1) StopResetMotion();
    }

    private void ApplyResetBounds(RectInt32 bounds)
    {
        if (bounds == _shownBounds) return;

        var resized = bounds.Width != _shownBounds.Width || bounds.Height != _shownBounds.Height;
        _shownBounds = bounds;
        if (resized)
        {
            AppWindow.MoveAndResize(bounds);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                OverlayWindow.ApplyRoundedRegions(_hwnd, [new PixelRect(0, 0, bounds.Width, bounds.Height)],
                    (int)Math.Round(8 * _resetTargetScale));
            }
        }
        else
        {
            AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
        }
    }

    private void StopResetMotion()
    {
        if (!_resetMotion.IsRunning) return;

        _resetMotion.Stop();
        ResetArrowMotion.X = 0;
        ResetPositionButton.ClearValue(Control.BorderBrushProperty);
        ResetPositionButton.ClearValue(Control.BorderThicknessProperty);
    }


    private void OnDragPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_closing || _dragPointerId is not null || sender is not FrameworkElement handle ||
            !args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed ||
            !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) ||
            !handle.CapturePointer(args.Pointer))
        {
            return;
        }

        _animation.Stop();
        _animating = false;
        Root.Opacity = PanelContent.Opacity = 1;
        PanelContent.Translation = System.Numerics.Vector3.Zero;
        SetContentScale(1);
        StopResetMotion();
        _dragMonitors = _monitors.GetMonitors();
        _dragPointerId = args.Pointer.PointerId;
        _dragStartCursor = new PointInt32(x, y);
        _dragStartBounds = _shownBounds;
        _dragHandle = handle;
        _resizeDrag = ReferenceEquals(handle, ResizeGrip);
        args.Handled = true;
    }

    private void OnDragMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_dragPointerId != args.Pointer.PointerId ||
            !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y))
        {
            return;
        }

        var dx = x - _dragStartCursor.X;
        var dy = y - _dragStartCursor.Y;
        if (!_dragMoved && Math.Abs(dx) < DragThresholdPixels && Math.Abs(dy) < DragThresholdPixels)
        {
            return;
        }

        if ((_resizeDrag ? FindDragMonitor(_dragStartBounds.X, _dragStartBounds.Y) : FindDragMonitor(x, y)) is not { } monitor)
        {
            return;
        }

        _dragMoved = true;
        _dragMonitor = monitor;
        var area = monitor.WorkingArea ?? monitor.Bounds;
        var bounds = _resizeDrag ? _dragStartBounds : ResolveBounds(monitor, _settings.GetSettings().StartMenuPosition);
        if (_resizeDrag)
        {
            var maxWidth = area.X + area.Width - bounds.X;
            var maxHeight = area.Y + area.Height - bounds.Y;
            if (maxWidth <= 0 || maxHeight <= 0)
            {
                return;
            }

            var minWidth = Math.Min(maxWidth, (int)Math.Round(MinimumWidthDips * monitor.ScaleFactor));
            var minHeight = Math.Min(maxHeight, (int)Math.Round(MinimumHeightDips * monitor.ScaleFactor));
            bounds.Width = Math.Clamp(_dragStartBounds.Width + dx, minWidth, maxWidth);
            bounds.Height = Math.Clamp(_dragStartBounds.Height + dy, minHeight, maxHeight);
        }
        else
        {
            bounds.X = Math.Clamp(_dragStartBounds.X + dx, area.X, area.X + Math.Max(0, area.Width - bounds.Width));
            bounds.Y = Math.Clamp(_dragStartBounds.Y + dy, area.Y, area.Y + Math.Max(0, area.Height - bounds.Height));
        }

        if (bounds == _shownBounds)
        {
            return;
        }

        var resized = bounds.Width != _shownBounds.Width || bounds.Height != _shownBounds.Height;
        _shownBounds = bounds;
        if (resized)
        {
            AppWindow.MoveAndResize(bounds);
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                OverlayWindow.ApplyRoundedRegions(_hwnd, [new PixelRect(0, 0, bounds.Width, bounds.Height)],
                    (int)Math.Round(8 * monitor.ScaleFactor));
            }
        }
        else
        {
            AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
        }

        args.Handled = true;
    }

    private MonitorInfo? FindDragMonitor(int x, int y)
    {
        foreach (var monitor in _dragMonitors)
        {
            var bounds = monitor.Bounds;
            if (x >= bounds.X && y >= bounds.Y && x < bounds.X + bounds.Width && y < bounds.Y + bounds.Height)
            {
                return monitor;
            }
        }

        return null;
    }

    private void OnDragReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_dragPointerId == args.Pointer.PointerId)
        {
            var handle = _dragHandle;
            FinishDrag();
            handle?.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }
    }

    private void OnDragCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        if (_dragPointerId == args.Pointer.PointerId)
        {
            FinishDrag();
        }
    }

    private void FinishDrag()
    {
        _dragPointerId = null;
        _dragHandle = null;
        _dragMoved = false;
        _dragMonitors = [];
        var monitor = _dragMonitor;
        _dragMonitor = null;
        if (_closed || monitor is null)
        {
            return;
        }

        var area = monitor.WorkingArea ?? monitor.Bounds;
        var settings = _settings.GetSettings();
        var previous = settings.StartMenuPosition;
        var position = new StartMenuPosition(
            monitor.DeviceName,
            ToFraction((_shownBounds.X - area.X) / (double)Math.Max(1, area.Width - _shownBounds.Width)),
            ToFraction((_shownBounds.Y - area.Y) / (double)Math.Max(1, area.Height - _shownBounds.Height)),
            _resizeDrag ? (int)Math.Round(_shownBounds.Width / monitor.ScaleFactor) : previous?.WidthDips,
            _resizeDrag ? (int)Math.Round(_shownBounds.Height / monitor.ScaleFactor) : previous?.HeightDips);
        if (settings.StartMenuPosition != position)
        {
            _settings.SetSettings(UserSettingsEditor.With(settings, startMenuPosition: position));
        }
    }

    public void Toggle()
    {
        if (_powerDialog is not null)
        {
            return;
        }

        if (IsShown && !_closing)
        {
            HideMenu();
        }
        else
        {
            ShowNearTaskbar();
        }
    }

    public void HideMenu()
    {
        if (_closed || !AppWindow.IsVisible || _closing)
        {
            return;
        }

        if (_dragPointerId is not null)
        {
            var handle = _dragHandle;
            FinishDrag();
            handle?.ReleasePointerCaptures();
        }

        _openFlyout?.Hide();
        StopResetMotion();
        if (_themes.ReduceMotion)
        {
            _animating = false;
            _closing = false;
            AppWindow.Hide();
            MenuVisibilityChanged?.Invoke(this, false);
            _animation.Stop();
            _outsideWatch.Stop();
            return;
        }

        _animating = true;
        _slidingIn = false;
        _closing = true;
        CaptureAnimationStart();
        _watch.Restart();
        _animation.Start();
    }

    private void CaptureAnimationStart()
    {
        _backgroundFrom = Root.Opacity;
        _translationFrom = PanelContent.Translation;
        _scaleFrom = ContentScale.ScaleX;
    }

    private void CheckOutsideClick()
    {
        var down = OverlayWindow.IsLeftButtonDown();
        if (_dragPointerId is null && _powerDialog is null && _openFlyout is null && down && !_pointerDown && OverlayWindow.TryGetCursorPosition(_hwnd, out var px, out var py) &&
            (px < 0 || py < 0 || px >= _shownBounds.Width || py >= _shownBounds.Height) &&
            !_isOverDockStartTile())
        {
            HideMenu();
        }
        _pointerDown = down;
    }

    private void RenderAnimation()
    {
        if (!_animating)
        {
            return;
        }

        var duration = _slidingIn ? SlideInMilliseconds : SlideOutMilliseconds;
        var progress = _themes.ReduceMotion ? 1 : Math.Clamp(_watch.Elapsed.TotalMilliseconds / duration, 0, 1);
        var remaining = 1 - progress;
        var motion = _slidingIn
            ? 1 - (remaining * remaining * remaining * remaining)
            : progress * (2 - progress);
        var fade = _slidingIn
            ? EaseOutCubic(Math.Clamp(progress / 0.82, 0, 1))
            : Math.Clamp(progress / 0.9, 0, 1);
        var targetOpacity = _slidingIn ? 1 : 0;
        Root.Opacity = Lerp(_backgroundFrom, targetOpacity, fade);
        var targetTranslation = new System.Numerics.Vector3(0, _slidingIn ? 0 : ContentFallDips, 0);
        PanelContent.Translation = System.Numerics.Vector3.Lerp(_translationFrom, targetTranslation, (float)motion);
        SetContentScale(Lerp(_scaleFrom, _slidingIn ? 1 : ContentEndScale, motion));

        if (progress < 1)
        {
            return;
        }

        _animating = false;
        _animation.Stop();
        if (!_slidingIn)
        {
            _closing = false;
            AppWindow.Hide();
            MenuVisibilityChanged?.Invoke(this, false);
            _outsideWatch.Stop();
        }
    }

    private void SetContentScale(double scale)
    {
        ContentScale.ScaleX = scale;
        ContentScale.ScaleY = scale;
    }

    private static double Lerp(double from, double to, double progress) => from + ((to - from) * progress);

    private static double EaseOutCubic(double progress)
    {
        var remaining = 1 - progress;
        return 1 - (remaining * remaining * remaining);
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId) &&
                (OwnsWindow(hwnd) || (Application.Current as App)?.IsReplacedSystemMenu(processId) == true))
            {
                return;
            }

            if (_powerDialog is null && _openFlyout is null && !_isOverDockStartTile())
            {
                HideMenu();
            }
        });
    }

    private void ApplyFilter(string? query)
    {
        var trimmed = query?.Trim();
        var searching = !string.IsNullOrEmpty(trimmed);
        var pinned = !searching && PinnedButton.IsChecked == true;
        IEnumerable<StartMenuItemViewModel> matches = _items;

        if (searching)
        {
            matches = _items.Where(item =>
                    item.Name.Contains(trimmed!, StringComparison.CurrentCultureIgnoreCase) ||
                    item.ApplicationId.Contains(trimmed!, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.Name.StartsWith(trimmed!, StringComparison.CurrentCultureIgnoreCase));
        }
        else if (pinned)
        {
            var byId = _items.ToLookup(item => item.ApplicationId, StringComparer.OrdinalIgnoreCase);
            matches = _settings.GetSettings().DockPinnedApps
                .Select(id => byId[id].FirstOrDefault())
                .OfType<StartMenuItemViewModel>();
        }

        AppsGrid.ItemsSource = matches.ToArray();
        _needsTextRefresh = true;
        ResultsLabel.Text = searching ? $"Найдено: {AppsGrid.Items.Count}" : pinned ? "Из Dock" : "Все приложения";
        EmptyText.Text = _catalogFailed ? "Не удалось загрузить приложения"
            : !_catalogReady ? "Загрузка приложений…"
            : searching ? "Ничего не найдено"
            : pinned ? "Закрепите приложение через контекстное меню" : "Нет приложений";
        EmptyText.Visibility = AppsGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ApplyFilter(SearchBox.Text);

    private void OnPinnedFilterChanged(object sender, RoutedEventArgs e)
    {
        if (SearchBox.Text.Length == 0)
        {
            ApplyFilter(string.Empty);
        }
        else
        {
            SearchBox.Text = string.Empty;
        }
    }

    private void OnSearchKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter && AppsGrid.Items.FirstOrDefault() is StartMenuItemViewModel first)
        {
            ActivateItem(first);
            args.Handled = true;
        }
        else if (args.Key == VirtualKey.Down && AppsGrid.ContainerFromIndex(0) is Control firstTile)
        {
            args.Handled = firstTile.Focus(FocusState.Keyboard);
        }
    }

    private void ActivateItem(StartMenuItemViewModel item)
    {
        HideMenu();
        ItemActivated?.Invoke(this, item);
    }

    private void OnAppItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StartMenuItemViewModel item)
        {
            ActivateItem(item);
        }
    }

    /// <summary>
    /// Правая кнопка по плитке приложения: открыть, показать файл программы в проводнике
    /// или закрепить приложение в dock. Меню не скрывает «Пуск» — пользователь может
    /// выбрать ещё одно действие.
    /// </summary>
    private void OnAppItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            VisualTreeSearch.FindDataContext<StartMenuItemViewModel>(source) is not { } item)
        {
            return;
        }

        e.Handled = true;

        var flyout = new MenuFlyout();

        var open = new MenuFlyoutItem { Text = "Открыть" };
        open.Click += (_, _) =>
        {
            ActivateItem(item);
        };
        flyout.Items.Add(open);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var pinned = _settings.GetSettings().DockPinnedApps;
        var isPinned = pinned.Any(id => string.Equals(id, item.ApplicationId, StringComparison.OrdinalIgnoreCase));

        var pin = new MenuFlyoutItem { Text = isPinned ? "Открепить от Dock" : "Закрепить в Dock" };
        pin.Click += (_, _) => PinToggleRequested?.Invoke(this, item);
        flyout.Items.Add(pin);

        ApplicationContextMenu.AddFileActions(flyout, item.ExecutablePath);

        flyout.Opened += OnFlyoutOpened;
        flyout.Closed += OnFlyoutClosed;
        flyout.ShowAt(AppsGrid, new FlyoutShowOptions { Position = e.GetPosition(AppsGrid) });
    }

    private void OnFlyoutOpened(object? sender, object args) => _openFlyout = sender as FlyoutBase;

    private void OnFlyoutClosed(object? sender, object args)
    {
        if (ReferenceEquals(_openFlyout, sender))
        {
            _openFlyout = null;
        }
    }

    private void OnMainWindowClick(object sender, RoutedEventArgs e)
    {
        HideMenu();
        MainWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        HideMenu();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnExplorerClick(object sender, RoutedEventArgs e)
    {
        HideMenu();
        ExplorerRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string target })
        {
            HideMenu();
            ShellTargets.Open(target);
        }
    }

    private void OnLockClick(object sender, RoutedEventArgs e)
    {
        HideMenu();
        if (!LockWorkStation())
        {
            ShowActionError("Не удалось заблокировать компьютер.");
        }
    }

    private async void OnPowerClick(object sender, RoutedEventArgs e)
    {
        if (_powerDialog is not null || Root.XamlRoot is null ||
            sender is not MenuFlyoutItem { Tag: "/r" or "/s" } item)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
            Title = item.Text,
            Content = "Сохраните работу в открытых приложениях.",
            PrimaryButtonText = item.Text,
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Close,
        };

        _powerDialog = dialog;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || _closed)
            {
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "shutdown.exe"),
                CreateNoWindow = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add((string)item.Tag);
            startInfo.ArgumentList.Add("/t");
            startInfo.ArgumentList.Add("0");

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("shutdown.exe did not start.");
            await process.WaitForExitAsync();
            if (process.ExitCode == 0)
            {
                HideMenu();
            }
            else
            {
                ShowActionError("Windows отклонила команду питания.");
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Trace.WriteLine(exception);
            ShowActionError("Не удалось выполнить команду питания.");
        }
        finally
        {
            _powerDialog = null;
        }
    }

    internal void ShowLaunchError(StartMenuItemViewModel item) =>
        ShowActionError($"Не удалось открыть «{item.Name}».");

    private void ShowActionError(string message)
    {
        if (!_closed)
        {
            ShowNearTaskbar();
            ResultsLabel.Text = message;
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && _powerDialog is null)
        {
            HideMenu();
            args.Handled = true;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    /// <summary>Тот же Acrylic-фон, что у остальных панелей, но с ползунком меню «Пуск».</summary>
    private void ApplyBackdrop()
    {
        if (_closed)
        {
            return;
        }

        var previous = _backdrop;
        SystemBackdrop = null;
        previous?.Dispose();
        _backdrop = _themes.CreatePanelBackdrop(PanelSurface.StartMenu) as PanelBackdrop;
        SystemBackdrop = _backdrop;
    }

    /// <summary>Пользователь выбрал приложение.</summary>
    public event EventHandler<StartMenuItemViewModel>? ItemActivated;

    internal event EventHandler<bool>? MenuVisibilityChanged;

    /// <summary>Просят закрепить или открепить приложение в dock.</summary>
    public event EventHandler<StartMenuItemViewModel>? PinToggleRequested;

    /// <summary>Нажата кнопка «Glaze Shell»: открыть главное окно приложения.</summary>
    public event EventHandler? MainWindowRequested;

    /// <summary>Нажата кнопка «Параметры».</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>Нажата кнопка «Проводник».</summary>
    public event EventHandler? ExplorerRequested;
}
