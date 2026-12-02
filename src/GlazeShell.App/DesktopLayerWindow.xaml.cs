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
    private double _bottomInset;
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
    internal Func<string, bool>? PinToDock { get; set; }
    internal bool DockReplacesTaskbar { get; set; }
    internal bool DockAvailable { get; private set; }

    internal void UpdateAppearance(bool topBar, bool dock, int dockSizePercent)
    {
        _topInset = topBar ? 50 : 20;
        DockAvailable = dock;
        _bottomInset = dock ? Math.Clamp(72 * dockSizePercent / 100.0, 56, 126) : 20;
        _themes.ApplyFromSettings(Root);
        UpdateGridInsets();
        UpdatePlacement();
    }

    private void UpdateGridInsets()
    {
        var available = Math.Max(0, Root.ActualHeight - 122);
        var top = Math.Min(_topInset, available / 2);
        IconsHost.Margin = new Thickness(16, top, 16, Math.Min(_bottomInset, available - top));
        ConfigureGrid();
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

    private void OnIconDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_suppressDesktopTap && sender is FrameworkElement { DataContext: DesktopIconViewModel icon })
        {
            _ = ViewModel.ActivateAsync(icon);
        }
    }

    private void OnIconsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (HandleGridShortcut(e)) return;
        if (e.Key == global::Windows.System.VirtualKey.Enter &&
            IconsHost.SelectedItem is DesktopIconViewModel icon)
        {
            e.Handled = true;
            _ = ViewModel.ActivateAsync(icon);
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
        if (sender is not FrameworkElement { DataContext: DesktopIconViewModel icon } tile)
        {
            return;
        }

        if (!IconsHost.SelectedItems.Contains(icon)) IconsHost.SelectedItem = icon;
        ShowDesktopMenu(CreateItemMenu(icon), tile, e);
    }

    private MenuFlyout CreateDesktopMenu() => new() { MenuFlyoutPresenterStyle = (Style)Root.Resources["DesktopMenuStyle"] };

    private static void AddMenuItem(MenuFlyout menu, string label, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void ShowDesktopMenu(FlyoutBase menu, FrameworkElement anchor, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        _contextFlyout?.Hide();
        OverlayWindow.SetNonActivating(_hwnd, false);
        _ = OverlayWindow.ActivateForInput(_hwnd);
        PlaceAtDesktopLevel();

        _contextFlyout = menu;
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
        menu.ShowAt(anchor, new FlyoutShowOptions { Position = e.GetPosition(anchor) });
    }

    /// <summary>
    /// Light dismiss меню слоя: клик мимо окна деактивирует его, и меню закрывается.
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        _contextFlyout?.Hide();
    }
}
