using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GlazeShell.App;

/// <summary>
/// Безопасный слой рабочего стола Glaze: неактивирующее окно уровня рабочего стола
/// (<c>HWND_BOTTOM</c>), которое показывает значки приложений активной вкладки
/// <see cref="IDesktopManager"/>. Не заменяет Explorer, не перекрывает обычные окна и
/// показывается без перехвата фокуса.
/// </summary>
public sealed partial class DesktopLayerWindow : Window
{
    private readonly ShellMonitorTarget _monitorTarget;
    private readonly IMonitorManager _monitors;
    private readonly ThemeApplicator _themes;
    private readonly IDisposable _displayChanged;
    private readonly IDisposable _foregroundChanged;
    private readonly FileLogger _logger;
    private double _topInset;
    private RectInt32? _dockBounds;
    private nint _hwnd;

    internal bool OwnsWindow(nint hwnd) => hwnd != 0 && hwnd == _hwnd && !_closed;
    private bool _closed;
    private bool _iconsReady;
    private bool _hidExplorerIcons;
    private bool? _desktopLayerPlaced;
    private FlyoutBase? _contextFlyout;

    public DesktopLayerWindow(
        IDesktopManager desktopManager,
        IApplicationManager applications,
        IApplicationLauncher launcher,
        IEventManager events,
        IMonitorManager monitors,
        ThemeApplicator themes,
        JsonUserDataStore store,
        FileLogger logger)
    {
        ArgumentNullException.ThrowIfNull(monitors);

        _monitorTarget = new ShellMonitorTarget(monitors);
        _monitors = monitors;
        _themes = themes;
        _logger = logger;

        ViewModel = new DesktopLayerViewModel(
            desktopManager,
            applications,
            launcher,
            events,
            DispatcherQueue);

        _gridStore = store;
        _grid = store.LoadDesktopGrid();
        InitializeComponent();
        InitializeGridInteraction();
        _displayChanged = events.Subscribe<DisplayChanged>(OnDisplayChanged);
        _foregroundChanged = events.Subscribe<ForegroundWindowChanged>(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_closed && _pointerStart is null && _contextFlyout is null && _desktopDialog is null)
                PlaceAtDesktopLevel();
        }));
        Root.SizeChanged += (_, _) => UpdateGridInsets();
        _themes.ApplyFromSettings(Root);

        AppWindow.IsShownInSwitchers = false;
        Title = "Glaze Shell — Desktop Layer";

        // Слой показывается без активации, поэтому Activated не приходит и x:Bind
        // не обновлялись бы: значки оставались бы пустыми.
        Bindings?.Update();

        ConfigureDesktopLevelWindow();

        Activated += OnActivated;

        Closed += (_, _) =>
        {
            _closed = true;
            _contextFlyout?.Hide();
            _desktopDialog?.Hide();
            Root.ReleasePointerCaptures();
            _displayChanged.Dispose();
            _foregroundChanged.Dispose();
            ViewModel.Icons.CollectionChanged -= OnDesktopItemsChanged;
            ViewModel.Dispose();
            Activated -= OnActivated;

            // Значки Explorer возвращаются при любом закрытии слоя: пользователь не должен
            // остаться с пустым рабочим столом, если слой выключили или приложение вышло.
            if (_hidExplorerIcons) ShowExplorerIcons();
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        };

        // Аварийное завершение не проходит через Closed: отдельный обработчик возвращает
        // значки, чтобы падение не оставило рабочий стол без них.
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        _ = InitializeDesktopAsync();
    }

    public DesktopLayerViewModel ViewModel { get; }
    internal Action? OpenGlazeSettings { get; set; }
    internal delegate bool PinApplication(string id, out bool added);
    internal PinApplication? PinToDock { get; set; }
    internal Func<string, RectInt32?>? GetDockTileBounds { get; set; }
    internal Func<nint, PixelRect?, WindowTransitionKind, Task>? PlayLaunchTransition { get; set; }
    private long _launchSequence;
    internal bool DockAvailable { get; private set; }

    internal void UpdateAppearance(bool topBar, bool dock)
    {
        _topInset = topBar ? 50 : 20;
        DockAvailable = dock;
        _themes.ApplyFromSettings(Root);
        UpdateGridInsets();
        UpdatePlacement();
    }

    private void UpdateGridInsets()
    {
        var available = Math.Max(0, Root.ActualHeight - 122);
        var top = Math.Min(_topInset, available / 2);
        var side = _grid.IconSize <= DesktopGridPreferences.SmallIconSize ? 4 : 16;
        IconsHost.Margin = new Thickness(side, top, side, 8);
        ConfigureGrid();
    }

    internal void UpdateDockBounds(RectInt32? bounds)
    {
        _dockBounds = bounds;
        ConfigureGrid();
    }

    private global::Windows.Foundation.Rect DockExclusion()
    {
        if (_dockBounds is not { } dock || !OverlayWindow.TryGetWindowBounds(_hwnd, out var desktop))
            return default;

        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var left = (dock.X - desktop.X) / scale - IconsHost.Margin.Left - 4;
        var top = (dock.Y - desktop.Y) / scale - IconsHost.Margin.Top - 4;
        var viewport = new global::Windows.Foundation.Rect(0, 0, IconsHost.ActualWidth, IconsHost.ActualHeight);
        var exclusion = new global::Windows.Foundation.Rect(left, top, dock.Width / scale + 8, dock.Height / scale + 8);
        exclusion.Intersect(viewport);
        return exclusion.IsEmpty ? default : exclusion;
    }

    private async Task AnimatePinAsync(DesktopIconViewModel icon, string applicationId)
    {
        if (_themes.ReduceMotion ||
            IconsHost.ContainerFromItem(icon) is not GridViewItem tile ||
            !OverlayWindow.TryGetWindowBounds(_hwnd, out var desktop)) return;

        var bounds = tile.TransformToVisual(InteractionOverlay)
            .TransformBounds(new global::Windows.Foundation.Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
        var scale = Root.XamlRoot?.RasterizationScale ?? 1;
        var size = Math.Max(24, icon.IconSlotSize - 14);
        var fromX = bounds.X + (bounds.Width - size) / 2;
        var fromY = bounds.Y + 7;
        var copy = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(10),
            Background = icon.Icon is null ? icon.FallbackBrush : null,
            Child = icon.Icon is { } source ? new Image { Source = source } : new TextBlock
            {
                Text = icon.Initial,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        Canvas.SetLeft(copy, fromX);
        Canvas.SetTop(copy, fromY);
        InteractionOverlay.Children.Add(copy);
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var motion = new UiFrameLoop(DispatcherQueue, () =>
        {
            var progress = UiFrameLoop.Progress(start, 360);
            if (_closed || progress >= 1)
            {
                finished.TrySetResult();
                return;
            }

            var target = GetDockTileBounds?.Invoke(applicationId) ?? _dockBounds;
            if (target is not { } dock) return;
            var eased = UiFrameLoop.Ease(progress);
            var toX = (dock.X + dock.Width / 2.0 - desktop.X) / scale;
            var toY = (dock.Y + dock.Height / 2.0 - desktop.Y) / scale;
            var currentSize = size + (28 - size) * eased;
            copy.Width = currentSize;
            copy.Height = currentSize;
            Canvas.SetLeft(copy, fromX + (toX - size / 2 - fromX) * eased + (size - currentSize) / 2);
            Canvas.SetTop(copy, fromY + (toY - size / 2 - fromY) * eased + (size - currentSize) / 2
                - 34 * Math.Sin(Math.PI * progress));
            copy.Opacity = Math.Min(1, (1 - progress) * 5);
        });
        motion.Start();
        try { await finished.Task; }
        finally
        {
            motion.Stop();
            InteractionOverlay.Children.Remove(copy);
        }
    }

    private async Task InitializeDesktopAsync()
    {
        _ = LoadNewFileTemplatesAsync();
        await ViewModel.InitializeAsync();
        if (_closed) return;
        _iconsReady = true;
        PlaceAtDesktopLevel();
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        if (_hidExplorerIcons) ShowExplorerIcons();
    }

    /// <summary>Показывает значки Explorer, если слой их скрыл.</summary>
    private static void ShowExplorerIcons()
    {
        try
        {
            WindowsUiRestorer.ShowDesktopIcons();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // Восстановление повторит «Восстановить UI» или следующий запуск.
            System.Diagnostics.Trace.WriteLine($"GlazeShell.DesktopLayer: restoring desktop icons failed. {exception}");
        }
    }

    /// <summary>
    /// Настраивает окно: без рамки и панели задач, с уровня рабочего стола. В отличие от
    /// панелей, слой не topmost: обычные окна всегда остаются над ним.
    /// </summary>
    private void ConfigureDesktopLevelWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = false;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);

        // Tool window + уровень рабочего стола: слой не появляется в Alt+Tab и остаётся
        // под всеми обычными окнами. Кнопки панели задач у слоя нет.
        var nativeRegistration = new DesktopLayerRegistration(_hwnd, QueueWallpaperRefresh);
        Closed += (_, _) => nativeRegistration.Dispose();
        AppWindow.Changed += (sender, change) =>
        {
            if (!_closed && (change.DidVisibilityChange || change.DidPresenterChange))
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_closed) OverlayWindow.EnsureDesktopLayerStyles(_hwnd);
                });
        };

        UpdatePlacement();
    }

    /// <summary>
    /// Ставит окно на весь основной монитор (в физических пикселях, как dock): слой
    /// повторяет границы монитора, чтобы значки лежали на видимой части экрана.
    /// </summary>
    private void UpdatePlacement()
    {
        if (_closed)
        {
            return;
        }

        var monitor = _monitorTarget.Target;

        if (monitor is null)
        {
            return;
        }

        var bounds = monitor.Bounds;
        AppWindow.MoveAndResize(new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        QueueWallpaperRefresh();
        UpdateGridInsets();

        // MoveAndResize поднимает окно в Z-порядке: уровень рабочего стола возвращается
        // после каждого перемещения.
        PlaceAtDesktopLevel();
    }

    private void PlaceAtDesktopLevel()
    {
        if (_closed || !_iconsReady) return;
        OverlayWindow.EnsureDesktopLayerStyles(_hwnd);
        var placed = VirtualDesktopStrip.EnsureWindowOnCurrentDesktop(_hwnd) &&
            WindowsUiRestorer.PositionDesktopLayer(_hwnd);
        if (placed && !AppWindow.IsVisible)
        {
            OverlayWindow.ShowWithoutActivation(_hwnd);
            AppWindow.IsShownInSwitchers = false;
            OverlayWindow.EnsureDesktopLayerStyles(_hwnd);
            placed = WindowsUiRestorer.PositionDesktopLayer(_hwnd);
        }
        if (placed)
        {
            _hidExplorerIcons |= WindowsUiRestorer.HideDesktopIcons();
        }
        else
        {
            if (AppWindow.IsVisible) AppWindow.Hide();
            if (_hidExplorerIcons) ShowExplorerIcons();
        }
        if (_desktopLayerPlaced != placed)
        {
            _desktopLayerPlaced = placed;
            _logger.Write(placed ? GlazeLogLevel.Information : GlazeLogLevel.Warning, "DesktopLayer",
                placed ? $"The desktop layer is above Explorer and has {ViewModel.Icons.Count} items."
                    : "The desktop layer could not be placed above Explorer. Windows desktop icons remain available.");
        }
    }

    internal void RefreshDesktopPlacement()
    {
        PlaceAtDesktopLevel();
        QueueWallpaperRefresh();
    }

    private void OnDisplayChanged(DisplayChanged changed)
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed)
            {
                return;
            }

            _monitorTarget.Update(changed.Monitors);
            UpdatePlacement();
        });
    }

    private async Task ActivateIconAsync(DesktopIconViewModel icon)
    {
        if (_closed) return;
        var sequence = ++_launchSequence;
        PixelRect? origin = null;
        nint previousForeground = 0;
        var transition = PlayLaunchTransition;

        try
        {
            if (!_themes.ReduceMotion && IconsHost.ContainerFromItem(icon) is GridViewItem tile)
            {
                if (transition is not null &&
                    FindDesktopIconArt(tile) is { } art &&
                    art.ActualWidth > 0 && art.ActualHeight > 0 &&
                    OverlayWindow.TryGetWindowBounds(_hwnd, out var desktop))
                {
                    var center = art.TransformToVisual(Root).TransformPoint(
                        new global::Windows.Foundation.Point(art.ActualWidth / 2, art.ActualHeight / 2));
                    var dpi = Root.XamlRoot?.RasterizationScale ?? 1;
                    var size = Math.Max(1, (int)Math.Round(6 * dpi));
                    origin = new PixelRect(
                        desktop.X + (int)Math.Round(center.X * dpi) - size / 2,
                        desktop.Y + (int)Math.Round(center.Y * dpi) - size / 2,
                        size, size);
                    _ = OverlayWindow.TryGetForegroundWindow(out previousForeground, out _);
                }

                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(tile);
                visual.CenterPoint = new System.Numerics.Vector3((float)(tile.ActualWidth / 2), (float)(tile.ActualHeight / 2), 0);
                var scale = visual.Compositor.CreateVector3KeyFrameAnimation();
                scale.InsertKeyFrame(0, new System.Numerics.Vector3(0.9f, 0.9f, 1));
                scale.InsertKeyFrame(1, System.Numerics.Vector3.One);
                scale.Duration = TimeSpan.FromMilliseconds(165);
                visual.StartAnimation(nameof(visual.Scale), scale);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "DesktopLayer", "The launch feedback could not be animated.", exception);
        }

        var processId = await ViewModel.ActivateAsync(icon);
        if (transition is null || origin is null || processId is not > 0 || processId == Environment.ProcessId)
        {
            return;
        }

        // Only animate the process returned by the launch, never whichever window happens
        // to open next. If ShellExecute delegated to another process, launch stays native.
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            while (!_closed && !_themes.ReduceMotion && sequence == _launchSequence &&
                   System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < 900)
            {
                if (OverlayWindow.TryGetForegroundWindow(out var window, out var actualProcessId) &&
                    window != previousForeground && actualProcessId == (uint)processId.Value &&
                    DesktopThumbnail.CanUseLiveSource(window) &&
                    SwitchableApplicationProvider.TryGetGroupId(window, out _))
                {
                    await transition(window, origin, WindowTransitionKind.OpenFromDesktop);
                    return;
                }

                await Task.Delay(33);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "DesktopLayer", "The launched window could not be animated.", exception);
        }
    }

    private static FrameworkElement? FindDesktopIconArt(DependencyObject root)
    {
        if (root is FrameworkElement { Name: "DesktopIconArt" } art) return art;

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindDesktopIconArt(VisualTreeHelper.GetChild(root, index)) is { } child) return child;
        }

        return null;
    }

    private void OnIconsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (HandleGridShortcut(e)) return;
        if (e.Key == global::Windows.System.VirtualKey.Enter &&
            IconsHost.SelectedItem is DesktopIconViewModel icon)
        {
            e.Handled = true;
            _ = ActivateIconAsync(icon);
        }
    }

    private void OnDesktopTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_suppressDesktopTap) { _suppressDesktopTap = false; return; }
        for (var element = e.OriginalSource as DependencyObject; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is GridViewItem or ScrollBar)
            {
                return;
            }
        }

        IconsHost.SelectedItem = null;
        // A collapsed/not-yet-realized grid has no captured pointer sequence.
        // On this path the native desktop window has not activated itself.
        if (e.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse &&
            !KeyIsDown(global::Windows.System.VirtualKey.Control) &&
            !KeyIsDown(global::Windows.System.VirtualKey.Shift) &&
            !OverlayWindow.IsPointerOverAnotherWindow(_hwnd) &&
            OverlayWindow.TryGetForegroundWindow(out var window, out var processId))
            MinimizeForBlankClick((window, processId));
    }

    private void OnDesktopRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var menu = CreateDesktopMenu();
        AddGridCommands(menu);
        AddMenuItem(menu, "Открыть папку рабочего стола", "", () => ShellTargets.Open("shell:Desktop"));
        AddMenuItem(menu, "Корзина", "", () => ShellTargets.Open("shell:RecycleBinFolder"));
        menu.Items.Add(new MenuFlyoutSeparator());
        AddMenuItem(menu, "Параметры экрана", "", () => ShellTargets.Open("ms-settings:display"));
        AddMenuItem(menu, "Персонализация", "", () => ShellTargets.Open("ms-settings:personalization"));
        AddCommand(menu.Items, "Открыть в Терминале", "", OpenTerminalAsync);
        if (OpenGlazeSettings is { } openSettings)
        {
            AddMenuItem(menu, "Настройки Glaze Shell", "", openSettings);
        }
        ShowDesktopMenu(menu, Root, e);
    }

    private void OnIconRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DesktopIconViewModel icon })
        {
            return;
        }

        if (!IconsHost.SelectedItems.Contains(icon))
        {
            IconsHost.SelectedItems.Clear();
            IconsHost.SelectedItems.Add(icon);
        }
        ShowItemMenu(icon, e);
    }

    private MenuFlyout CreateDesktopMenu() => new() { MenuFlyoutPresenterStyle = (Style)Root.Resources["DesktopMenuStyle"] };

    private void ShowItemMenu(DesktopIconViewModel icon, RightTappedRoutedEventArgs e)
    {
        const double edgeGap = 12;
        var menu = CreateItemMenu(icon);
        var content = (ScrollViewer)menu.Content;
        var click = e.GetPosition(Root);
        var top = IconsHost.Margin.Top + edgeGap;
        var bottom = Root.ActualHeight - edgeGap;
        content.Padding = new Thickness(6);
        content.MaxWidth = Math.Max(1, Root.ActualWidth - edgeGap * 2);
        content.Measure(new global::Windows.Foundation.Size(content.MaxWidth, double.PositiveInfinity));
        var x = Math.Clamp(click.X, edgeGap, Math.Max(edgeGap, Root.ActualWidth - edgeGap - content.DesiredSize.Width));
        var dock = DockExclusion();
        if (dock.Width > 0 && x < dock.Right + IconsHost.Margin.Left &&
            x + content.DesiredSize.Width > dock.Left + IconsHost.Margin.Left)
            bottom = dock.Top + IconsHost.Margin.Top - edgeGap;

        content.MaxHeight = Math.Max(1, bottom - top);
        var height = Math.Min(content.DesiredSize.Height, content.MaxHeight);
        var y = click.Y + height > bottom && click.Y - height >= top ? click.Y - height : click.Y;
        Canvas.SetLeft(ItemMenuAnchor, x);
        Canvas.SetTop(ItemMenuAnchor, Math.Clamp(y, top, Math.Max(top, bottom - height)));
        InteractionOverlay.UpdateLayout();
        ShowDesktopMenu(menu, ItemMenuAnchor, e,
            new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }

    private void AddMenuItem(MenuFlyout menu, string label, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => DispatchDesktopMenuCommand(() =>
        {
            action();
            return Task.CompletedTask;
        });
        menu.Items.Add(item);
    }

    private void ShowDesktopMenu(FlyoutBase menu, FrameworkElement anchor, RightTappedRoutedEventArgs e, FlyoutShowOptions? options = null)
    {
        e.Handled = true;
        CancelGridInteraction();
        _contextFlyout?.Hide();
        OverlayWindow.SetNonActivating(_hwnd, false);
        _ = OverlayWindow.ActivateForInput(_hwnd);
        PlaceAtDesktopLevel();

        _contextFlyout = menu;
        menu.Opened += (_, _) => ThemeApplicator.ApplyTransientTheme(Root);
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_contextFlyout, menu))
            {
                return;
            }

            _contextFlyout = null;
            if (!_closed)
            {
                PlaceAtDesktopLevel();
            }
        };
        try
        {
            menu.ShowAt(anchor, options ?? new FlyoutShowOptions { Position = e.GetPosition(anchor) });
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (ReferenceEquals(_contextFlyout, menu)) _contextFlyout = null;
            PlaceAtDesktopLevel();
            _logger.Write(GlazeLogLevel.Warning, "DesktopLayer", "The context menu could not be opened.", exception);
        }
    }

    /// <summary>
    /// Сброс перетаскивания при потере фокуса. Меню закрывает сам WinUI (light dismiss).
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        // A WinUI popup can temporarily take activation from its owner.
        // Do not mistake activation of our own menu for an outside click.
        if (!_nativeFileDrag && _contextFlyout is null && _desktopDialog is null) CancelGridInteraction();
    }
}
