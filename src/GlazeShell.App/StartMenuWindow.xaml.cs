using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using MonitorBounds = GlazeShell.Core.Models.MonitorBounds;
using StartMenuEdge = GlazeShell.Core.Models.StartMenuEdge;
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
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;

namespace GlazeShell.App;

public sealed partial class StartMenuWindow : Window
{
    private const int WidthDips = 420;
    private const int MaximumWidthDips = 480;
    private const int TileIconDips = 32;

    private const int HeightDips = 580;
    private const int MinimumWidthDips = 350;
    private const int MinimumHeightDips = 300;

    /// <summary>Минимальный отступ сверху и снизу от рабочей области.</summary>
    private const int ScreenMarginDips = 14;
    private const int DragThresholdPixels = 4;

    private const int TileMinimumWidthDips = 84;
    private const int CornerRadiusDips = 16;
    private const double SlideInMilliseconds = 360;
    private const double SlideOutMilliseconds = 280;
    private const double ResetMilliseconds = 385;

    private readonly ThemeApplicator _themes;
    private readonly IMonitorManager _monitors;
    private readonly ISettingsManager _settings;
    private readonly Func<bool> _isOverDockStartTile;
    private readonly IDisposable _settingsChanged;
    private readonly List<StartMenuItemViewModel> _items = [];
    private readonly UiFrameLoop _animation;
    private readonly UiFrameLoop _resetMotion;
    private readonly UiFrameLoop _dragResizeMotion;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _outsideWatch;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _materialSettle;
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
    private double _offsetFrom;
    private double _windowOffset;
    private PointInt32 _appliedOffset;
    private StartMenuEdge _slideEdge;
    private MonitorBounds? _slideMonitor;
    private double _menuScale = 1;
    private bool _readyRegionQueued;
    private GlazeShell.Core.Theming.GlassBackdrop? _backdropSample;
    private (bool HighContrast, bool Enabled, int Transparency, ElementTheme Theme, string? BaseColor)? _backdropKey;
    private global::Windows.UI.Color _panelTint;
    private byte _panelOpacity;
    private readonly SolidColorBrush _panelFill = new();
    private Storyboard? _materialFade;
    private global::Windows.UI.Color _materialTarget;
    private PanelBackdrop? _backdrop;
    private ContentDialog? _powerDialog;
    private FlyoutBase? _openFlyout;
    private bool _catalogReady;
    private bool _catalogFailed;
    private bool _dragMoved;
    private uint? _dragPointerId;
    private PointInt32 _dragStartCursor;
    private RectInt32 _dragStartBounds;
    private (RectInt32 Bounds, double Scale)? _pendingDragResize;
    private (PixelRegion Region, PixelRect? Clip)? _appliedRegion;
    private FrameworkElement? _dragHandle;
    private bool _resizeDrag;
    private MonitorInfo? _dragMonitor;
    private IReadOnlyList<MonitorInfo> _dragMonitors = [];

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
        ConfigureStartControls();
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
        Panel.Background = _panelFill;
        Root.Loaded += (_, _) => RefreshAppearance();
        Root.SizeChanged += (_, _) => QueueArrangedRegion();

        var lastSettings = settings.GetSettings();
        _settingsChanged = events.Subscribe<SettingsChanged>(changed =>
        {
            void Refresh()
            {
                if (_closed) return;
                var prior = lastSettings;
                var current = settings.GetSettings();
                lastSettings = current;
                var impact = Core.Settings.SettingsImpacts.Between(prior, current);
                if (IsShown && (impact & (Core.Settings.SettingsImpact.StartMaterial | Core.Settings.SettingsImpact.Motion)) != 0)
                    RefreshAppearance();
                if (PinnedButton.IsChecked == true && !prior.DockPinnedApps.SequenceEqual(current.DockPinnedApps, StringComparer.OrdinalIgnoreCase))
                    ApplyFilter(SearchBox.Text);
            }
            if (DispatcherQueue.HasThreadAccess) Refresh();
            else _ = DispatcherQueue.TryEnqueue(Refresh);
        });

        _animation = new UiFrameLoop(DispatcherQueue, RenderAnimation);
        _resetMotion = new UiFrameLoop(DispatcherQueue, RenderResetMotion);
        _dragResizeMotion = new UiFrameLoop(DispatcherQueue, FlushDragResize);
        _outsideWatch = DispatcherQueue.CreateTimer();
        _outsideWatch.Interval = TimeSpan.FromMilliseconds(50);
        _outsideWatch.Tick += (_, _) => CheckOutsideClick();
        _materialSettle = DispatcherQueue.CreateTimer();
        _materialSettle.Interval = TimeSpan.FromMilliseconds(70);
        _materialSettle.IsRepeating = false;
        _materialSettle.Tick += (_, _) => UpdatePanelFill();

        Activated += OnActivated;
        Closed += (_, _) =>
        {
            _closed = true;
            MenuVisibilityChanged?.Invoke(this, false);
            _powerDialog?.Hide();
            _animation.Stop();
            StopResetMotion();
            _dragResizeMotion.Stop();
            _pendingDragResize = null;
            _outsideWatch.Stop();
            _materialSettle.Stop();
            _materialFade?.Stop();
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

        if (_hwnd == 0)
        {
            _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: true);
        }
        var settings = _settings.GetSettings();
        var placement = settings.StartMenuPosition;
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

        var reversing = AppWindow.IsVisible && _closing;
        _slidingIn = true;
        _closing = false;
        _animation.Stop();

        if (!reversing)
        {
            _slideEdge = settings.StartMenuEdge;
            _slideMonitor = monitor.Bounds;
            _menuScale = monitor.ScaleFactor;
            var bounds = ResolveBounds(monitor, placement, _slideEdge);
            _shownBounds = bounds;
            if (placement is not null)
            {
                UpdateSlideEdge(monitor);
                if (_slideEdge != settings.StartMenuEdge)
                    _settings.SetSettings(UserSettingsEditor.With(settings, startMenuEdge: _slideEdge));
            }
            _backdropSample = GlazeShell.Windows.SystemStatus.ScreenLuminance.Sample(
                bounds.X, bounds.Y, bounds.Width, bounds.Height);
            RefreshAppearance();
            _windowOffset = _themes.ReduceMotion ? 0 : 1;
            _appliedOffset = ResolveSlideOffset(_windowOffset);
            var position = WithVisibilityOffset(bounds);
            var regionApplied = TryApplyMenuRegion(bounds, _menuScale, redraw: false);
            if (AppWindow.Position.X != position.X || AppWindow.Position.Y != position.Y ||
                AppWindow.Size.Width != position.Width || AppWindow.Size.Height != position.Height)
            {
                AppWindow.MoveAndResize(position);
            }
            if (!regionApplied) _ = TryApplyMenuRegion(bounds, _menuScale, redraw: true);
        }

        _pointerDown = OverlayWindow.IsLeftButtonDown();
        _animating = true;

        if (!reversing)
        {
            if (SearchBox.Text.Length != 0) SearchBox.Text = string.Empty;
            else if (AppsGrid.ItemsSource is null) ApplyFilter(string.Empty);
        }

        _offsetFrom = _windowOffset;
        if (!reversing)
        {
            MenuVisibilityChanged?.Invoke(this, true);
            AppWindow.Show();
            Activate();
        }
        if (!OverlayWindow.TryGetForegroundWindow(out var foreground, out _) || foreground != _hwnd)
        {
            _ = OverlayWindow.ActivateForInput(_hwnd);
        }

        SearchBox.Focus(FocusState.Programmatic);
        _outsideWatch.Start();
        QueueArrangedRegion();

        if (_themes.ReduceMotion)
        {
            SetWindowOffset(0);
            _animating = false;
            return;
        }

        _watch.Restart();
        _animation.Start();
    }

    private static RectInt32 ResolveBounds(MonitorInfo monitor, StartMenuPosition? placement, StartMenuEdge edge)
    {
        var area = monitor.WorkingArea ?? monitor.Bounds;
        var scale = monitor.ScaleFactor;
        var margin = (int)Math.Round(ScreenMarginDips * scale);
        var width = Math.Max(1, Math.Min((int)Math.Round(Math.Clamp(placement?.WidthDips ?? WidthDips, MinimumWidthDips, MaximumWidthDips) * scale), area.Width - (margin * 2)));
        var height = Math.Max(1, Math.Min((int)Math.Round(Math.Clamp(placement?.HeightDips ?? HeightDips, MinimumHeightDips, 4096) * scale), area.Height - (margin * 2)));
        var horizontalSpace = Math.Max(0, area.Width - width);
        var verticalSpace = Math.Max(0, area.Height - height);
        var x = area.X + (edge switch
        {
            StartMenuEdge.Left => Math.Min(margin, horizontalSpace),
            StartMenuEdge.Right => Math.Max(0, horizontalSpace - margin),
            _ => horizontalSpace / 2,
        });
        var y = area.Y + (edge switch
        {
            StartMenuEdge.Top => Math.Min(margin, verticalSpace),
            StartMenuEdge.Bottom => Math.Max(0, verticalSpace - margin),
            _ => verticalSpace / 2,
        });
        if (placement is not null)
        {
            x = area.X + (int)Math.Round(ToFraction(placement.Horizontal) * horizontalSpace);
            y = area.Y + (int)Math.Round(ToFraction(placement.Vertical) * verticalSpace);
        }

        return new RectInt32(x, y, width, height);
    }

    private static double ToFraction(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private void OnResetPositionClick(object sender, RoutedEventArgs args)
    {
        if (_closed || _animating || _dragPointerId is not null || _resetMotion.IsRunning ||
            _monitors.GetPrimaryMonitor() is not { IsConnected: true } monitor)
        {
            return;
        }

        _resetFrom = _shownBounds;
        _resetTarget = ResolveBounds(monitor, null, _slideEdge);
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

        ResetPositionButton.BorderBrush = StartBrush("StartFocusInk");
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

    private void ApplyResetBounds(RectInt32 bounds) => ApplyLiveBounds(bounds, _resetTargetScale);

    private void ApplyLiveBounds(RectInt32 bounds, double scale)
    {
        var resized = bounds.Width != _shownBounds.Width || bounds.Height != _shownBounds.Height;
        var moved = bounds.X != _shownBounds.X || bounds.Y != _shownBounds.Y;
        var scaleChanged = _menuScale != scale;
        _menuScale = scale;
        _shownBounds = bounds;
        if (resized)
        {
            var painted = ArrangedBounds(bounds);
            _ = TryApplyMenuRegion(painted, scale, redraw: false);
            AppWindow.MoveAndResize(WithVisibilityOffset(bounds));
            QueueArrangedRegion();
        }
        else if (moved)
        {
            var position = WithVisibilityOffset(bounds);
            AppWindow.Move(new PointInt32(position.X, position.Y));
        }
        if (!resized && scaleChanged) QueueArrangedRegion();
    }

    private RectInt32 WithVisibilityOffset(RectInt32 bounds)
    {
        bounds.X += _appliedOffset.X;
        bounds.Y += _appliedOffset.Y;
        return bounds;
    }

    private void SetWindowOffset(double offset)
    {
        var movingOut = offset > _windowOffset;
        _windowOffset = offset;
        var pixels = ResolveSlideOffset(offset);
        if (pixels.X == _appliedOffset.X && pixels.Y == _appliedOffset.Y) return;
        _appliedOffset = pixels;
        var position = WithVisibilityOffset(_shownBounds);
        if (movingOut) _ = TryApplyMenuRegion(_shownBounds, _menuScale, redraw: true);
        AppWindow.Move(new PointInt32(position.X, position.Y));
        if (!movingOut) _ = TryApplyMenuRegion(_shownBounds, _menuScale, redraw: true);
    }

    private PointInt32 ResolveSlideOffset(double progress)
    {
        if (_slideMonitor is not { } monitor || progress == 0) return default;

        var bounds = _shownBounds;
        return _slideEdge switch
        {
            StartMenuEdge.Left => new((int)Math.Round((monitor.X - bounds.X - bounds.Width) * progress), 0),
            StartMenuEdge.Top => new(0, (int)Math.Round((monitor.Y - bounds.Y - bounds.Height) * progress)),
            StartMenuEdge.Bottom => new(0, (int)Math.Round((monitor.Y + monitor.Height - bounds.Y) * progress)),
            _ => new((int)Math.Round((monitor.X + monitor.Width - bounds.X) * progress), 0),
        };
    }

    private void UpdateSlideEdge(MonitorInfo monitor)
    {
        _slideMonitor = monitor.Bounds;
        var bounds = new MonitorBounds(_shownBounds.X, _shownBounds.Y, _shownBounds.Width, _shownBounds.Height);
        _slideEdge = StartMenuPosition.NearestEdge(bounds, monitor.WorkingArea ?? monitor.Bounds, _slideEdge);
    }

    private RectInt32 ArrangedBounds(RectInt32 bounds)
    {
        var scale = Root.XamlRoot?.RasterizationScale ?? _menuScale;
        if (Root.ActualWidth > 0) bounds.Width = Math.Min(bounds.Width, Math.Max(1, (int)Math.Round(Root.ActualWidth * scale)));
        if (Root.ActualHeight > 0) bounds.Height = Math.Min(bounds.Height, Math.Max(1, (int)Math.Round(Root.ActualHeight * scale)));
        return bounds;
    }

    private void QueueArrangedRegion()
    {
        if (_closed || _hwnd == 0 || !AppWindow.IsVisible || _readyRegionQueued) return;
        _readyRegionQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _readyRegionQueued = false;
            if (!_closed && AppWindow.IsVisible)
                _ = TryApplyMenuRegion(ArrangedBounds(_shownBounds), _menuScale, redraw: false);
        });
    }


    private void StopResetMotion()
    {
        if (!_resetMotion.IsRunning) return;

        _resetMotion.Stop();
        ResetArrowMotion.X = 0;
        ResetPositionButton.BorderBrush = StartBrush("StartControlBorder");
        ResetPositionButton.ClearValue(Control.BorderThicknessProperty);
    }


    private void OnDragPressed(object sender, PointerRoutedEventArgs args)
    {
        if (_animating || _dragPointerId is not null || sender is not FrameworkElement handle ||
            !args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed ||
            !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) ||
            !handle.CapturePointer(args.Pointer))
        {
            return;
        }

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
        var bounds = _dragStartBounds;
        if (_resizeDrag)
        {
            var maxWidth = Math.Min(area.X + area.Width - bounds.X, (int)Math.Round(MaximumWidthDips * monitor.ScaleFactor));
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

        if (_resizeDrag)
        {
            _pendingDragResize = (bounds, monitor.ScaleFactor);
            _dragResizeMotion.Start();
        }
        else
        {
            ApplyLiveBounds(bounds, monitor.ScaleFactor);
        }

        args.Handled = true;
    }

    private void FlushDragResize()
    {
        _dragResizeMotion.Stop();
        var pending = _pendingDragResize;
        _pendingDragResize = null;
        if (!_closed && pending is { } resize) ApplyLiveBounds(resize.Bounds, resize.Scale);
    }

    private MonitorInfo? FindDragMonitor(int x, int y)
    {
        foreach (var monitor in _dragMonitors)
        {
            if (Contains(monitor.Bounds, x, y))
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
            if (_resizeDrag) OnDragMoved(sender, args);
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
        FlushDragResize();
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
        UpdateSlideEdge(monitor);
        if (settings.StartMenuPosition != position || settings.StartMenuEdge != _slideEdge)
        {
            _settings.SetSettings(UserSettingsEditor.With(settings, startMenuPosition: position, startMenuEdge: _slideEdge));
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
        var resetInterrupted = _resetMotion.IsRunning;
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
        if (_windowOffset == 0)
        {
            var centerX = _shownBounds.X + _shownBounds.Width / 2;
            var centerY = _shownBounds.Y + _shownBounds.Height / 2;
            var monitor = _monitors.GetMonitors()
                .FirstOrDefault(candidate => candidate.IsConnected && Contains(candidate.Bounds, centerX, centerY));
            if (monitor is not null)
            {
                if (resetInterrupted) UpdateSlideEdge(monitor);
                else _slideMonitor = monitor.Bounds;
            }
        }
        _offsetFrom = _windowOffset;
        _watch.Restart();
        _animation.Start();
    }

    private static bool Contains(MonitorBounds bounds, int x, int y) =>
        x >= bounds.X && y >= bounds.Y && x < bounds.X + bounds.Width && y < bounds.Y + bounds.Height;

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

        var distance = _slidingIn ? _offsetFrom : 1 - _offsetFrom;
        var duration = (_slidingIn ? SlideInMilliseconds : SlideOutMilliseconds) * Math.Max(0.35, distance);
        var progress = _themes.ReduceMotion ? 1 : Math.Clamp(_watch.Elapsed.TotalMilliseconds / duration, 0, 1);
        var motion = _slidingIn ? EaseOutCubic(progress) : progress * progress * (3 - 2 * progress);
        SetWindowOffset(Lerp(_offsetFrom, _slidingIn ? 0 : 1, motion));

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

        var visible = matches.ToArray();
        if (AppsGrid.ItemsSource is not StartMenuItemViewModel[] current || !visible.SequenceEqual(current))
        {
            AppsGrid.ItemsSource = visible;
        }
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

    private void OnFlyoutOpened(object? sender, object args)
    {
        _openFlyout = sender as FlyoutBase;
        ThemeApplicator.ApplyTransientTheme(Root);
    }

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

        ThemeApplicator.PrepareGlazeDialog(dialog, Root);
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

    private bool TryApplyMenuRegion(RectInt32 bounds, double scale, bool redraw)
    {
        var radius = Math.Max(1, (int)Math.Round(CornerRadiusDips * scale));
        var region = new PixelRegion(new PixelRect(0, 0, bounds.Width, bounds.Height), radius);
        PixelRect? clip = null;
        if (_windowOffset != 0 && _slideMonitor is { } monitor)
        {
            var position = WithVisibilityOffset(bounds);
            var left = Math.Clamp(monitor.X - position.X, 0, bounds.Width);
            var top = Math.Clamp(monitor.Y - position.Y, 0, bounds.Height);
            var right = Math.Clamp(monitor.X + monitor.Width - position.X, left, bounds.Width);
            var bottom = Math.Clamp(monitor.Y + monitor.Height - position.Y, top, bounds.Height);
            if (left != 0 || top != 0 || right != bounds.Width || bottom != bounds.Height)
                clip = new PixelRect(left, top, right - left, bottom - top);
        }

        var shape = (region, clip);
        if (_appliedRegion == shape) return true;
        if (!OverlayWindow.ApplyRoundedRegion(_hwnd, region, redraw, clip)) return false;

        _appliedRegion = shape;
        return true;
    }

    private void RefreshAppearance()
    {
        if (_closed) return;

        _themes.ApplyFromSettings(Root, Root, PanelSurface.StartMenu, _backdropSample);
        var colors = GlazePalette.Create(Root.RequestedTheme == ElementTheme.Light, _themes.BaseColorId, _themes.AccentId, 0);
        var material = ThemeApplicator.GetReadingMaterial(Root);
        _panelTint = _themes.HighContrast
            ? ((SolidColorBrush)Application.Current.Resources["GlazeStartMenuGlassBrush"]).Color : material?.Colors.Glass ?? colors.Glass;
        _panelOpacity = material?.Opacity ?? byte.MaxValue;
        UpdateStartPalette(material?.Colors ?? colors);

        var key = (_themes.HighContrast, _themes.TransparencyEnabled, _themes.StartMenuTransparency, Root.RequestedTheme, _themes.BaseColorId);
        if (_backdropKey != key)
        {
            _backdropKey = key;
            if (!_themes.TransparencyEnabled || _themes.HighContrast)
            {
                _materialFade?.Stop();
                _materialFade = null;
                _panelFill.Color = _panelTint;
            }
            _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.StartMenu, _panelTint, OnMaterialChanged, bindClientBrushFirst: true);
        }
        _backdrop?.UpdateTint(_panelTint);
        UpdatePanelFill();
    }

    private SolidColorBrush StartBrush(string key) => (SolidColorBrush)Root.Resources[key];

    private void OnAppsGridSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (AppsGrid.ItemsPanelRoot is ItemsWrapGrid panel) UpdateAppTileWidth(panel);
    }

    private void OnAppsPanelLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is ItemsWrapGrid panel) UpdateAppTileWidth(panel);
    }

    private void UpdateAppTileWidth(ItemsWrapGrid panel)
    {
        var width = AppsGrid.ActualWidth;
        if (width <= 0) return;
        var columns = Math.Max(1, (int)(width / TileMinimumWidthDips));
        var scale = AppsGrid.XamlRoot?.RasterizationScale ?? _menuScale;
        panel.ItemWidth = Math.Max(1, Math.Floor(width * scale / columns) / scale);
    }

    private void ConfigureStartControls()
    {
        ConfigureStartButton(PinnedButton, "ToggleButton");
        foreach (var button in new[] { StartHomeButton, ResetPositionButton, StartExplorerButton, StartFoldersButton,
            StartSettingsButton, StartPowerButton })
        {
            ConfigureStartButton(button, "Button");
        }

        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            SearchBox.Resources["TextControlBackground" + state] = StartBrush("StartClearBrush");
            SearchBox.Resources["TextControlBorderBrush" + state] = StartBrush("StartClearBrush");
            SearchBox.Resources["TextControlForeground" + state] = StartBrush("StartControlInk");
            SearchBox.Resources["TextControlPlaceholderForeground" + state] = StartBrush("StartControlSecondaryInk");
            SearchBox.Resources["TextControlButtonBackground" + state] = StartBrush("StartClearBrush");
            SearchBox.Resources["TextControlButtonForeground" + state] = StartBrush("StartControlInk");
            SearchBox.Resources["TextControlButtonBorderBrush" + state] = StartBrush("StartClearBrush");
        }

        SearchBox.Resources["TextControlButtonBackgroundPressed"] = StartBrush("StartControlPressed");
        SearchBox.Resources["TextControlButtonForegroundPressed"] = StartBrush("StartControlInk");
        SearchBox.Resources["TextControlButtonBorderBrushPressed"] = StartBrush("StartClearBrush");
        SearchBox.Background = StartBrush("StartClearBrush");
    }

    private void ConfigureStartButton(ButtonBase button, string kind)
    {
        var ink = StartBrush("StartControlInk");
        var fill = StartBrush("StartControlFill");
        var hover = StartBrush("StartControlHover");
        var pressed = StartBrush("StartControlPressed");
        var edge = StartBrush("StartControlBorder");
        var focus = StartBrush("StartFocusInk");
        button.Foreground = ink;
        button.Background = fill;
        button.BorderBrush = edge;

        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            var surface = state switch { "PointerOver" => hover, "Pressed" => pressed, _ => fill };
            button.Resources[kind + "Background" + state] = surface;
            button.Resources[kind + "Foreground" + state] = state == "Disabled"
                ? StartBrush("StartControlSecondaryInk") : ink;
            button.Resources[kind + "BorderBrush" + state] =
                button == ResetPositionButton && (state is "PointerOver" or "Pressed") ? focus : edge;
            if (button is not ToggleButton) continue;
            button.Resources[kind + "BackgroundChecked" + state] = pressed;
            button.Resources[kind + "ForegroundChecked" + state] = ink;
            button.Resources[kind + "BorderBrushChecked" + state] = focus;
        }
    }

    private void UpdateStartPalette(GlazeShell.App.Theming.GlazeTheme colors)
    {
        var shared = Application.Current.Resources;
        var contrast = _themes.HighContrast;
        var controlFill = contrast ? ((SolidColorBrush)shared["GlazePanelCardBrush"]).Color
            : GlazePalette.Mix(colors.Surface, colors.Elevated, 0.62);
        var hover = contrast ? controlFill : GlazePalette.Mix(controlFill, colors.DefaultAccent, 0.10);
        var pressed = contrast ? controlFill : GlazePalette.Mix(controlFill, colors.DefaultAccent, 0.19);
        var foreground = contrast ? ((SolidColorBrush)shared["GlazePanelTextPrimaryBrush"]).Color : colors.TextPrimary;
        var secondary = contrast ? ((SolidColorBrush)shared["GlazePanelTextSecondaryBrush"]).Color : colors.TextSecondary;
        var controlInk = contrast ? ((SolidColorBrush)shared["GlazePanelCardTextPrimaryBrush"]).Color
            : GlazePalette.EnsureContrast(colors.TextPrimary, controlFill, hover, pressed);
        var controlSecondary = contrast ? ((SolidColorBrush)shared["GlazePanelCardTextSecondaryBrush"]).Color
            : GlazePalette.EnsureContrast(colors.TextSecondary, controlFill, hover, pressed);
        var edge = contrast ? foreground : Microsoft.UI.Colors.Transparent;
        var focus = contrast ? foreground : GlazePalette.EnsureContrast(colors.AccentForeground, controlFill, hover, pressed);

        StartBrush("StartInk").Color = foreground;
        StartBrush("StartSecondaryInk").Color = secondary;
        StartBrush("StartControlInk").Color = controlInk;
        StartBrush("StartControlSecondaryInk").Color = controlSecondary;
        var alpha = (byte)(165 + 90 * _panelOpacity / 255);
        StartBrush("StartControlFill").Color = GlazePalette.WithAlpha(controlFill, alpha);
        StartBrush("StartControlBorder").Color = edge;
        StartBrush("StartFocusInk").Color = focus;
        StartBrush("StartControlHover").Color = GlazePalette.WithAlpha(hover, (byte)Math.Max((int)alpha, 218));
        StartBrush("StartControlPressed").Color = pressed;

        SearchBox.Foreground = StartBrush("StartControlInk");
        SearchBox.PlaceholderForeground = StartBrush("StartControlSecondaryInk");
        UpdateSearchFocus();
    }

    private void OnSearchSurfaceFocusChanged(object sender, RoutedEventArgs args) => UpdateSearchFocus();

    private void UpdateSearchFocus()
    {
        var focused = SearchBox.FocusState != FocusState.Unfocused;
        SearchSurface.Background = StartBrush(focused ? "StartControlHover" : "StartControlFill");
        SearchSurface.BorderBrush = StartBrush(focused && _themes.HighContrast ? "StartFocusInk" : "StartControlBorder");
    }

    private void OnMaterialChanged() => _ = DispatcherQueue.TryEnqueue(() =>
    {
        if (_closed) return;
        _materialSettle.Stop();
        if (!_themes.ReduceMotion && IsShown) _materialSettle.Start();
        else UpdatePanelFill();
    });

    private void UpdatePanelFill()
    {
        var target = _backdrop?.HasGlass == true
            ? GlazePalette.WithAlpha(_panelTint, _panelOpacity) : _panelTint;
        if (_materialFade is not null && _materialTarget == target && !_themes.ReduceMotion) return;

        var current = _panelFill.Color;
        _materialFade?.Stop();
        _materialFade = null;
        _materialTarget = target;
        if (!IsShown || _themes.HighContrast || _themes.ReduceMotion || current == target)
        {
            _panelFill.Color = target;
            return;
        }

        var fade = new Storyboard();
        var tint = new ColorAnimation
        {
            From = current,
            To = target,
            Duration = TimeSpan.FromMilliseconds(140),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(tint, _panelFill);
        Storyboard.SetTargetProperty(tint, nameof(SolidColorBrush.Color));
        fade.Children.Add(tint);
        _materialFade = fade;
        fade.Completed += (_, _) =>
        {
            if (_materialFade != fade) return;
            _materialFade = null;
            _panelFill.Color = target;
            fade.Stop();
        };
        fade.Begin();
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
