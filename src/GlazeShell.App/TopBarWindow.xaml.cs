using System.ComponentModel;
using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace GlazeShell.App;

/// <summary>
/// Плавающая верхняя панель (A6): topmost-окно без записи в панели задач во всю ширину
/// экрана. В покое чуть выезжает из-за верхнего края, при наведении раскрывается полностью.
/// Показывается без перехвата фокуса, по <c>Ctrl K</c> разрешает активацию и ставит фокус
/// в строку поиска Glance (B1).
/// </summary>
public sealed partial class TopBarWindow : Window
{
    private const int BarHeight = 30;

    /// <summary>Шаг громкости на одно нажатие аппаратной клавиши, в процентах.</summary>
    private const int VolumeStep = 1;

    /// <summary>Высота строки содержимого полосы: с неё начинается панель результатов.</summary>
    private const int BarContentHeight = 26;

    /// <summary>Сколько пикселей полосы видно над верхним краем экрана в свёрнутом виде.</summary>
    private const int PeekHeight = 22;

    /// <summary>Радиус нижних углов полосы.</summary>
    private const int BarRadius = 24;

    /// <summary>Ширина popover часов и календаря.</summary>
    private const int CalendarWidth = 360;

    /// <summary>Радиус всплывающих панелей.</summary>
    private const int PanelRadius = 32;

    /// <summary>Задержка сворачивания после ухода курсора.</summary>
    private static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(350);

    /// <summary>Сколько панель остаётся открытой после нажатия клавиши Windows.</summary>
    private static readonly TimeSpan RevealHold = TimeSpan.FromMilliseconds(1500);

    private readonly Window _owner;
    private readonly ThemeApplicator _themes;
    private readonly IDisposable _settingsChanged;
    private readonly IDisposable _displayChanged;
    private readonly ShellMonitorTarget _monitorTarget;
    private readonly DispatcherTimer _revealWatch = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _panelWarmup;
    private bool _panelWarmupStarted;
    private int _nextPanelWarmup;
    private bool _resultTextRefreshPending;
    private nint _hwnd;

    /// <summary>Последнее применённое положение окна: панель переносится только при изменении.</summary>
    private RectInt32 _placement;
    private int _screenLeft;
    private int _screenTop;
    private int _screenWidth;
    private int _windowHeightPx;
    private bool _searchPointerWasDown;
    private bool _searchFocusPending;
    private int _searchFocusRequest;
    private double _scale = 1.0;
    private double _reveal;
    private readonly UiFrameLoop _revealMotion;
    private double _revealTarget;
    private double _revealFrom;
    private long _revealStarted;
    private DateTimeOffset _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
    private readonly int _ownProcessId = Environment.ProcessId;
    private nint _foregroundHwnd;
    private bool _foreignForeground;
    private bool _autoHide;
    private bool _desktopForeground;

    /// <summary>Активно окно Glaze Shell: панель убирается, если включена настройка.</summary>
    private bool _ownForeground;

    /// <summary>Скрывать ли панель, пока активно окно Glaze Shell (настройка этапа 4).</summary>
    private bool _hideInOwnProcess;
    private GlazeShell.Core.Models.UserSettings _lastTopBarSettings;

    /// <summary>
    /// Разрешено ли полосе закрываться при открытом «Центре управления» (настройка
    /// <see cref="Core.Models.UserSettings.TopBarHidesWithQuickSettings"/>).
    /// </summary>
    private bool _topBarHidesWithQuickSettings;

    /// <summary>Окно сейчас активируемо и может держать клавиатуру (поиск или popover).</summary>
    private bool _inputEnabled;
    private bool _closed;
    private LanguageToastWindow? _languageToast;
    private LanguageToastWindow? _desktopToast;
    private bool _sharedDesktopSurface;
    private Brush? _originalBarFill;
    private Brush? _originalBarBorder;
    private readonly SolidColorBrush _clearBarBrush = new(Microsoft.UI.Colors.Transparent);
    private int? _lastLanguageId;
    private long _nextLanguageCheck;
    private VolumeToastWindow? _volumeToast;
    private readonly List<object> _popupOrder = [];
    private readonly List<object> _activePopups = [];
    private readonly Dictionary<string, DeviceToastWindow> _deviceToasts = new(StringComparer.Ordinal);
    private BluetoothPanelWindow? _bluetoothPanel;
    private NetworkPanelWindow? _networkPanel;

    /// <summary>Окно, активное до открытия поиска или popover: ему возвращается фокус.</summary>
    private nint _previousForegroundHwnd;

    /// <summary>Текущий Acrylic-backdrop полосы: нужен для восстановления после ресайза.</summary>
    private PanelBackdrop? _backdrop;
    private (int Transparency, global::Windows.UI.Color Tint)? _backdropKey;
    private nint _taskViewOverviewHwnd;

    public TopBarWindow(
        ISettingsManager settings,
        IApplicationManager applications,
        IApplicationLauncher launcher,
        IWindowManager windows,
        IEventManager events,
        IMonitorManager monitors,
        ThemeApplicator themes,
        Window owner,
        string? calendarDataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(applications);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(monitors);

        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _monitorTarget = new ShellMonitorTarget(monitors);
        _lastTopBarSettings = settings.GetSettings();
        _hideInOwnProcess = _lastTopBarSettings.HidePanelsInGlazeShell;
        _topBarHidesWithQuickSettings = _lastTopBarSettings.TopBarHidesWithQuickSettings;

        ViewModel = new TopBarViewModel(
            windows,
            launcher,
            new GlanceSearchCatalog(applications, windows),
            settings,
            events,
            DispatcherQueue);

        ViewModel.ShowVolumeCount = settings.GetSettings().TopBarVolumePercent;
        ViewModel.ShowAppIcons = settings.GetSettings().GlanceAppIcons;
        ViewModel.DeviceRowLimit = settings.GetSettings().TopBarDeviceRowLimit;

        InitializeComponent();
        InitializeUtilityPanels(applications, launcher, windows, calendarDataDirectory);
        PlannerPane.Configure(calendarDataDirectory);
        PlannerPane.PrefersReducedMotion = () => _themes.ReduceMotion;
        _revealMotion = new UiFrameLoop(DispatcherQueue, RenderReveal);
        OverviewDesktopPanel.SizeChanged += (_, _) =>
        {
            QueueOverlayBoundsUpdate();
            OverviewLayoutChanged?.Invoke();
        };
        SearchHit.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnSearchPointerPressed), true);
        ViewModel.Results.CollectionChanged += (_, _) => QueueOverlayBoundsUpdate();
        SearchBox.TextChanged += (_, _) => UpdateSearchPlaceholder();
        SearchBox.Loaded += (_, _) => UpdateSearchPlaceholder();
        Title = "Glaze Shell — Верхняя панель";

        // x:Bind в окне обновляются по событию Activated, а панель показывается без
        // активации (WS_EX_NOACTIVATE), поэтому Activated не приходит и привязки
        // оставались бы пустыми: без часов, индикаторов нагрузки и иконок.
        Bindings?.Update();

        ApplyPanelTheme();

        ConfigureOverlay();

        // Регион и высота окна зависят от разметки: сначала применяем после загрузки, а
        // затем при изменении размеров.
        Root.Loaded += (_, _) =>
        {
            UpdateOverlayBounds();
            StartRevealWatch();
            UpdateForegroundState();

            // Схема подписей считается по фону под полосой, а он известен только после
            // раскладки. Без пересчёта подписи оставались бы в цветах темы, пока
            // активное окно не сменится.
            QueueGlassTextRefresh();

            // Панели Wi-Fi и Bluetooth прогреваются сразу после старта: к моменту клика
            // их окна уже созданы и Acrylic подключён, поэтому прозрачность видна
            // с первого кадра, а не только после повторного открытия.
            QueueSystemPanelWarmup();
        };
        AppPill.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        RunningAppsPill.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        if (SearchHit is not null)
        {
            SearchHit.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        }
        StatusPill.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        ClockPill.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        SystemPill.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        ResultsPanel.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        QuickSettingsPanel.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        CalendarPanel.SizeChanged += (_, _) => QueueOverlayBoundsUpdate();
        PlannerPane.PopupHeightChanged += QueueOverlayBoundsUpdate;

        ResultsList.ContainerContentChanging += (_, args) =>
        {
            if (_closed || args.InRecycleQueue || _resultTextRefreshPending) return;
            _resultTextRefreshPending = DispatcherQueue.TryEnqueue(() =>
            {
                _resultTextRefreshPending = false;
                if (!_closed) ThemeApplicator.RefreshLocalText(ResultsPanel);
            });
        };

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.QuickSettings.PropertyChanged += OnQuickSettingsPropertyChanged;
        ViewModel.QuickSettings.VolumeChangedExternally += OnVolumeChangedExternally;
        ViewModel.Calendar.PropertyChanged += OnCalendarPropertyChanged;
        ViewModel.ActivateRequested += OnActivateRequested;
        ViewModel.ExplorerRequested += OnExplorerRequested;
        _settingsChanged = events.Subscribe<SettingsChanged>(OnSettingsChanged);
        _displayChanged = events.Subscribe<DisplayChanged>(OnDisplayChanged);
        Activated += OnActivated;

        Closed += (_, _) =>
        {
            _revealMotion.Stop();
            _inlineHeightLoop?.Stop();
            _closed = true;
            StopSystemPanelWarmup();
            _desktopToast?.Close();
            _desktopToast = null;
            _languageToast?.Close();
            _languageToast = null;
            _volumeToast?.Close();
            _volumeToast = null;
            foreach (var toast in _deviceToasts.Values) toast.Close();
            _deviceToasts.Clear();
            _bluetoothPanel?.Close();
            _bluetoothPanel = null;
            _networkPanel?.Close();
            _networkPanel = null;
            CloseUtilityWindows();
            _revealWatch.Stop();
            _revealWatch.Tick -= OnRevealWatchTick;
            ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            ViewModel.QuickSettings.PropertyChanged -= OnQuickSettingsPropertyChanged;
            ViewModel.QuickSettings.VolumeChangedExternally -= OnVolumeChangedExternally;
            ViewModel.Calendar.PropertyChanged -= OnCalendarPropertyChanged;
            ViewModel.ActivateRequested -= OnActivateRequested;
            ViewModel.ExplorerRequested -= OnExplorerRequested;
            ViewModel.Dispose();
            _settingsChanged.Dispose();
            _displayChanged.Dispose();
            _backdrop?.Dispose();
        };
    }

    public TopBarViewModel ViewModel { get; }

    /// <summary>
    /// Просьба открыть проводник Glaze Shell: окном владеет приложение, поэтому панель
    /// только пересылает запрос наружу.
    /// </summary>
    public event EventHandler<string?>? ExplorerRequested;

    /// <summary>
    /// Просьба закрыть Glaze Shell в трей: главное окно скрывается, панели и оформление
    /// продолжают работать. Окну трея владеет приложение, поэтому панель только просит.
    /// </summary>
    public event EventHandler? HideRequested;

    /// <summary>
    /// Показывает панель, временно разрешает активацию окна и ставит фокус в строку поиска.
    /// Вызывается по глобальной горячей клавише <c>Ctrl K</c>.
    /// </summary>
    public void FocusSearch()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            FocusSearchCore(clearText: true);
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() => FocusSearchCore(clearText: true));
    }

    /// <summary>
    /// Показывает панель на время после нажатия клавиши Windows: вызывается, когда
    /// Glaze Shell просит вывести верхнюю панель поверх активного приложения.
    /// </summary>
    public void Reveal()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            RevealCore();
            return;
        }

        _ = DispatcherQueue.TryEnqueue(RevealCore);
    }

    private void RevealCore()
    {
        if (_closed)
        {
            return;
        }

        _windowSwitch.Allow();
        _suppressed = false;
        _collapseAt = DateTimeOffset.UtcNow + RevealHold;
    }

    public bool IsRevealed => _taskViewBarVisible || _overviewVisible || !_suppressed &&
        (_reveal > 0.5 || DateTimeOffset.UtcNow < _collapseAt);

    private bool _suppressed;
    private bool _overviewVisible;
    private bool _taskViewBarVisible;
    private nint _movingWindow;
    private PixelRect? _movingBounds;
    private bool _moveZonesVisible;
    private int? _moveLayout;

    internal void SetWindowMove(nint window, PixelRect? bounds)
    {
        if (_closed) return;
        if (_movingWindow != window)
        {
            if (window != 0 && (_windowSwitch.Pending || !_windowSwitch.TryAllowWindowMove())) return;
            _movingWindow = window;
            if (window != 0)
            {
                _collapseAt = DateTimeOffset.MinValue;
                OverlayWindow.RaiseTopMost(_hwnd);
                SetRevealWatchInterval(interactive: true);
            }
            else SetMoveZonesVisible(false);
        }
        _movingBounds = bounds;
    }

    internal void SetMoveZonesVisible(bool visible)
    {
        visible &= _movingWindow != 0 && !_windowSwitch.Pending && !_windowSwitch.Closing;
        if (_closed || _moveZonesVisible == visible) return;
        _moveZonesVisible = visible;
        if (!visible) SetMoveLayout(null);
        QueueOverlayBoundsUpdate();
    }

    internal int? GetMoveLayout(int screenX, int screenY)
    {
        if (_movingWindow == 0 || !_moveZonesVisible || MoveLayoutPanel.Visibility != Visibility.Visible) return null;
        var position = AppWindow.Position;
        var point = new Point((screenX - position.X) / _scale, (screenY - position.Y) / _scale);
        return MoveLayoutPanel.GetLayoutAt(Root.TransformToVisual(MoveLayoutPanel).TransformPoint(point));
    }

    internal void SetMoveLayout(int? layout)
    {
        if (_moveLayout == layout) return;
        _moveLayout = layout;
        MoveLayoutPanel.Highlight(layout);
    }
    private readonly PanelSwitchState _windowSwitch = new();
    private bool _nativeHiddenForHandoff;
    private readonly PanelEdgeReveal _suppressedEdge = new();

    /// <summary>
    /// Полоса держится раскрытой, пока поверх рабочего стола открыто меню «Пуск».
    /// Настройка «скрывать панели в Glaze Shell» относится к большим окнам оболочки,
    /// а меню полосу не перекрывает — прятать её незачем.
    /// </summary>
    private bool _heldOpen;

    /// <summary>
    /// Удерживает полосу раскрытой независимо от того, что фокус ушёл в собственное
    /// окно оболочки. Нужно меню «Пуск» на рабочем столе.
    /// </summary>
    public void SetHeldOpen(bool held)
    {
        if (_heldOpen == held)
        {
            return;
        }

        _heldOpen = held;

        if (held)
        {
            _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
        }
    }

    internal bool IsOnMonitor(string monitorId) =>
        !_closed && string.Equals(_monitorTarget.Target?.Id, monitorId, StringComparison.Ordinal);

    internal event Action<Guid>? OverviewDesktopRequested;
    internal event Action<VirtualDesktopSlot>? OverviewDesktopRenameRequested;
    internal event Action<VirtualDesktopSlot>? OverviewDesktopRemoveRequested;
    internal event Action? OverviewLayoutChanged;
    private readonly List<Button> _overviewDesktopControls = [];
    private Border? _overviewHoveredCard;
    private Button? _overviewHoveredAction;
    private Guid? _overviewDropTarget;
    private Button? _overviewDesktopPressed;
    private Button? _lastOverviewDesktopButton;
    private long _lastOverviewDesktopClick;
    private bool _overviewPointerDown;
    private bool _boundsUpdatePending;
    private bool _glassRefreshPending;
    private readonly Dictionary<FrameworkElement, (double Width, double ContentHeight)> _popupMeasurements = [];
    private readonly List<PixelRegion> _appliedPopupRegions = [];
    private PixelRect? _appliedBarRegion;
    private int _appliedBarRadius;
    private readonly HashSet<FrameworkElement> _closingInlinePanels = [];
    private PointInt32? _lastStatusHoverPoint;
    private long _nextStatusHoverRefresh;

    internal void BeginPanelSwitch()
    {
        CancelSearchFocus();
        _windowSwitch.Begin();
        _revealMotion.Stop();
    }

    internal void EndPanelSwitch(bool dismiss)
    {
        _windowSwitch.End(dismiss, CursorAtTopEdge());
        if (dismiss)
        {
            _nativeHiddenForHandoff = true;
            OverlayWindow.HideWithoutActivation(_hwnd);

            _overviewVisible = false;
            ClearOverviewHover();
            _overviewDesktopPressed = null;
            CollapseOverviewElement(OverviewDesktops);
            CollapseOverviewElement(OverviewDesktopPanel);
            CollapseOverviewElement(SearchHit);
            _closingInlinePanels.Remove(OverviewDesktopPanel);
            _popupOrder.Remove(OverviewDesktopPanel);
            _popupMeasurements.Remove(OverviewDesktopPanel);
            SetSharedDesktopSurface(false);

            _collapseAt = DateTimeOffset.MinValue;
            _revealMotion.Stop();
            _reveal = _revealTarget = 0;
            UpdateOverlayBounds();
        }
    }

    private static void CollapseOverviewElement(UIElement element) =>
        TopBarPopupMotion.Hide(element, true, () =>
        {
            element.Visibility = Visibility.Collapsed;
        }, slide: false);

    private bool RestoreNativePanelForReveal()
    {
        if (!_nativeHiddenForHandoff) return true;
        if (_closed || _windowSwitch.Closing || _windowSwitch.Pending) return false;

        UpdateOverlayBounds();
        _nativeHiddenForHandoff = false;
        OverlayWindow.ShowWithoutActivation(_hwnd);
        return true;
    }

    internal void FinishPanelActivation(bool succeeded) => _windowSwitch.FinishActivation(succeeded);

    internal global::Windows.UI.Color? OverviewGlassColor =>
        ((_sharedDesktopSurface ? Root.Background : BarBackground.Background) as SolidColorBrush)?.Color;

    internal OverviewPanelPalette? OverviewPanelColors
    {
        get
        {
            if (_closed) return null;
            return Root.Resources.TryGetValue("GlazeBarCardFillBrush", out var fill) && fill is SolidColorBrush surface &&
                Root.Resources.TryGetValue("GlazeBarTextPrimaryBrush", out var primary) && primary is SolidColorBrush text &&
                Root.Resources.TryGetValue("GlazeBarTextSecondaryBrush", out var secondary) && secondary is SolidColorBrush details &&
                Root.Resources.TryGetValue("GlazeBarCardAccentBrush", out var accent) && accent is SolidColorBrush marker
                ? new OverviewPanelPalette(surface.Color, text.Color, details.Color, marker.Color)
                : null;
        }
    }

    private void ShowOverviewHeader()
    {
        SearchHit.Visibility = Visibility.Collapsed;
        OverviewDesktops.Visibility = Visibility.Visible;
        TopBarPopupMotion.Show(OverviewDesktops, _themes.ReduceMotion, slide: false);
    }

    internal void SetTaskViewMode(bool visible)
    {
        if (_closed || _taskViewBarVisible == visible) return;
        _taskViewBarVisible = visible;
        UpdateShelfSwitcherVisibility();
        if (!visible) _taskViewOverviewHwnd = 0;
        Layout.IsHitTestVisible = !visible;
        if (visible)
        {
            _windowSwitch.Allow();
            CancelSearchFocus();
            CollapseOverviewElement(OverviewDesktopPanel);
            SetSharedDesktopSurface(true);
            ShowOverviewHeader();
            RevealImmediately();
            OverlayWindow.RaiseTopMost(_hwnd);
        }
        else
        {
            CollapseOverviewElement(OverviewDesktops);
            SetSharedDesktopSurface(false);
            if (!_windowSwitch.Closing) SearchHit.Visibility = Visibility.Visible;
            UpdateForegroundState();
        }
        QueueOverlayBoundsUpdate();
    }

    public void SetOverviewVisible(bool visible)
    {
        if (_closed || _overviewVisible == visible)
        {
            return;
        }

        _overviewVisible = visible;
        UpdateShelfSwitcherVisibility();
        if (!visible) ClearOverviewHover();
        if (visible)
        {
            _windowSwitch.Allow();
            ShowOverviewHeader();
        }
        else
        {
            TopBarPopupMotion.Hide(OverviewDesktops, _themes.ReduceMotion, () =>
            {
                if (!_overviewVisible && !_closed)
                {
                    OverviewDesktops.Visibility = Visibility.Collapsed;
                    QueueOverlayBoundsUpdate();
                    if (!_windowSwitch.Closing)
                    {
                        SearchHit.Visibility = Visibility.Visible;
                        TopBarPopupMotion.Show(SearchHit, _themes.ReduceMotion, slide: false);
                    }
                }
            }, slide: false);
        }
        _overviewDesktopPressed = null;
        QueueOverlayBoundsUpdate();
        _overviewPointerDown = OverlayWindow.IsLeftButtonDown();
        if (!visible)
        {
            return;
        }

        CloseExternalPanels();
        ViewModel.ClearSearch();
        RefreshOverviewDesktops();
        QueueOverlayBoundsUpdate();
        SetRevealTarget(1);
        OverlayWindow.RaiseTopMost(_hwnd);
    }

    internal void ShowDesktopChanged(Guid id, string name)
    {
        if (_closed || _monitorTarget.Target is not { } monitor)
        {
            return;
        }

        _desktopToast ??= new LanguageToastWindow(_themes);
        _desktopToast.ShowDesktop(id, name, monitor, BarHeight + 10);
    }

    private void SetSharedDesktopSurface(bool shared)
    {
        if (_sharedDesktopSurface == shared)
        {
            return;
        }

        _sharedDesktopSurface = shared;
        if (shared)
        {
            _originalBarFill = BarBackground.Background;
            _originalBarBorder = BarBackground.BorderBrush;
            Root.Background = _originalBarFill;
            BarBackground.Background = _clearBarBrush;
            BarBackground.BorderBrush = _clearBarBrush;
            OverviewDesktopPanel.Background = _clearBarBrush;
        }
        else
        {
            Root.Background = _clearBarBrush;
            BarBackground.Background = _originalBarFill;
            BarBackground.BorderBrush = _originalBarBorder;
            OverviewDesktopPanel.Background = _originalBarFill;
        }
    }

    internal void KeepAboveOverview(nint overview)
    {
        if (_taskViewBarVisible) _taskViewOverviewHwnd = overview;
        if (!_nativeHiddenForHandoff) OverlayWindow.KeepAbove(_hwnd, overview);
    }

    internal void RefreshOverviewDesktops()
    {
        if (!_overviewVisible || _closed)
        {
            return;
        }

        var desktops = VirtualDesktopStrip.Read();
        var windowsByDesktop = VirtualDesktopStrip.ReadWindows();
        ClearOverviewHover();
        _overviewDesktopControls.Clear();
        OverviewDesktopButtons.Children.Clear();
        OverviewDesktopButtons.ColumnDefinitions.Clear();
        OverviewDesktopButtons.RowDefinitions.Clear();
        _popupMeasurements.Remove(OverviewDesktopPanel);
        OverviewDesktopActions.Children.Clear();
        var visibleColumns = Math.Clamp((int)((Math.Min(980, _screenWidth / _scale - 24) - 16) / 166), 1, 5);
        var columns = Math.Max(Math.Min(visibleColumns, desktops.Count), (desktops.Count + 1) / 2);
        for (var column = 0; column < columns; column++)
        {
            OverviewDesktopButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }
        OverviewDesktopButtons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        if (desktops.Count > columns)
        {
            OverviewDesktopButtons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        var index = 0;
        foreach (var desktop in desktops)
        {
            var caption = new TextBlock
            {
                Text = desktop.IsCurrent ? "✓ " + desktop.Name : desktop.Name,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Brush)Root.Resources["GlazeBarTextPrimaryBrush"],
            };
            var content = new StackPanel { Spacing = 5 };
            caption.Margin = new Thickness(0, 2, desktop.CanEdit ? 54 : 0, 0);
            content.Children.Add(caption);
            var windowList = new StackPanel { Spacing = 4 };
            var windows = desktop.Id is { } key ? windowsByDesktop.GetValueOrDefault(key) : null;
            if (windows is { Count: > 0 })
            {
                foreach (var window in windows.Take(4))
                {
                    windowList.Children.Add(DesktopWindowLabel(window.Title));
                }
                if (windows.Count > 4)
                {
                    windowList.Children.Add(DesktopWindowLabel("+" + (windows.Count - 4)));
                }
            }
            else
            {
                windowList.Children.Add(DesktopWindowLabel("Нет открытых окон"));
            }

            content.Children.Add(windowList);
            var surface = new Grid { Width = 164, MinHeight = 68 };
            if (desktop.Id is { } id && !desktop.IsCurrent)
            {
                var open = MakeOverviewDesktopButton(content);
                open.HorizontalAlignment = HorizontalAlignment.Stretch;
                open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                open.Tag = (Action)(() => OverviewDesktopRequested?.Invoke(id));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "Перейти на " + desktop.Name);
                surface.Children.Add(open);
            }
            else
            {
                content.Margin = new Thickness(9, 6, 9, 6);
                surface.Children.Add(content);
            }

            if (desktop.CanEdit)
            {
                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 3, 0),
                };
                var rename = MakeOverviewDesktopButton(DesktopWindowLabel("✎"));
                rename.Padding = new Thickness(5, 3, 5, 3);
                ToolTipService.SetToolTip(rename, "Переименовать «" + desktop.Name + "»");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(rename, "Переименовать рабочий стол " + desktop.Name);
                rename.Tag = (Action)(() => OverviewDesktopRenameRequested?.Invoke(desktop));
                actions.Children.Add(rename);
                var remove = MakeOverviewDesktopButton(DesktopWindowLabel("×"));
                remove.Padding = rename.Padding;
                remove.IsEnabled = desktops.Count > 1;
                ToolTipService.SetToolTip(remove, "Удалить «" + desktop.Name + "»");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Удалить рабочий стол " + desktop.Name);
                remove.Tag = (Action)(() => OverviewDesktopRemoveRequested?.Invoke(desktop));
                actions.Children.Add(remove);
                surface.Children.Add(actions);
            }

            surface.Children.Add(new Border
            {
                Width = 3,
                Height = 14,
                Margin = new Thickness(0, 9, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(2),
                Background = (Brush)Root.Resources["GlazeBarCardAccentBrush"],
                IsHitTestVisible = false,
                Visibility = desktop.IsCurrent ? Visibility.Visible : Visibility.Collapsed,
            });
            var card = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = (Brush)Root.Resources[desktop.IsCurrent ? "GlazeBarCardSelectedBrush" : "GlazeBarCardFillBrush"],
                BorderBrush = (Brush)Root.Resources["GlazeBarTextPrimaryBrush"],
                BorderThickness = new Thickness(_themes.HighContrast ? 1 : 0),
                Child = surface,
                Tag = !desktop.IsCurrent ? desktop.Id : null,
            };
            Grid.SetColumn(card, index % columns);
            Grid.SetRow(card, index / columns);
            OverviewDesktopButtons.Children.Add(card);
            index++;
        }

        var add = MakeOverviewDesktopButton(DesktopWindowLabel("+  Добавить стол"));
        add.MinWidth = 136;
        add.Height = 32;
        add.VerticalContentAlignment = VerticalAlignment.Center;
        add.HorizontalContentAlignment = HorizontalAlignment.Center;
        if (desktops.FirstOrDefault(desktop => desktop.IsCurrent && desktop.CanEdit)?.Id is { } anchor)
        {
            add.Tag = (Action)(() =>
            {
                if (VirtualDesktopStrip.TryInsert(anchor, after: true)) RefreshOverviewDesktops();
            });
        }
        else
        {
            add.IsEnabled = false;
        }
        OverviewDesktopActions.Children.Add(new Border
        {
            Background = (Brush)Root.Resources["GlazeBarCardFillBrush"],
            CornerRadius = new CornerRadius(8),
            Child = add,
        });

        QueueOverlayBoundsUpdate();
    }

    internal IReadOnlyList<PixelRect> GetOverviewBarBounds()
    {
        if ((!_overviewVisible && !_taskViewBarVisible) || _closed)
        {
            return [];
        }

        var position = AppWindow.Position;
        var bleed = Math.Max(1, (int)Math.Round(2 * _scale));
        var bar = new PixelRect(position.X, position.Y, _screenWidth, (int)Math.Round(BarHeight * _scale) + bleed);
        if (_taskViewBarVisible || OverviewDesktopPanel.ActualWidth <= 0 || OverviewDesktopPanel.ActualHeight <= 0)
        {
            return [bar];
        }

        var bounds = OverviewDesktopPanel.TransformToVisual(Root)
            .TransformBounds(new Rect(0, 0, OverviewDesktopPanel.ActualWidth, OverviewDesktopPanel.ActualHeight));
        return [bar, new PixelRect(position.X + (int)Math.Round(bounds.X * _scale) - bleed,
            position.Y + (int)Math.Round(OverviewDesktopPanel.Margin.Top * _scale) - bleed,
            (int)Math.Round(bounds.Width * _scale) + 2 * bleed,
            (int)Math.Round(bounds.Height * _scale) + 2 * bleed)];
    }

    internal void HighlightOverviewDropTarget(Guid? desktop)
    {
        if (!_overviewVisible || _closed) return;
        _overviewDropTarget = desktop;
        foreach (var card in OverviewDesktopButtons.Children.OfType<Border>())
            RepaintOverviewDesktopCard(card);
    }

    private void RepaintOverviewDesktopCard(Border card)
    {
        var isCurrent = card.Tag is not Guid;
        var drop = card.Tag is Guid id && id == _overviewDropTarget;
        var hover = ReferenceEquals(card, _overviewHoveredCard);
        var key = drop ? "GlazeBarCardSelectedBrush" :
            hover ? "GlazeBarActionHoverBrush" : isCurrent ? "GlazeBarCardSelectedBrush" : "GlazeBarCardFillBrush";
        card.Background = (Brush)Root.Resources[key];
        if (card.Child is Grid surface && surface.Children.LastOrDefault() is Border marker)
            marker.Visibility = (isCurrent || drop || hover) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetOverviewHover(Border? card, Button? action)
    {
        if (!ReferenceEquals(_overviewHoveredCard, card))
        {
            var previous = _overviewHoveredCard;
            _overviewHoveredCard = card;
            if (previous is not null) RepaintOverviewDesktopCard(previous);
            if (card is not null) RepaintOverviewDesktopCard(card);
        }

        if (!ReferenceEquals(_overviewHoveredAction, action))
        {
            if (_overviewHoveredAction is { IsEnabled: true } previous)
                _ = VisualStateManager.GoToState(previous, "Normal", !_themes.ReduceMotion);
            _overviewHoveredAction = action;
            if (action is { IsEnabled: true })
                _ = VisualStateManager.GoToState(action, "PointerOver", !_themes.ReduceMotion);
        }
    }

    private void ClearOverviewHover()
    {
        _overviewDropTarget = null;
        SetOverviewHover(null, null);
    }

    internal Guid? FindOverviewDesktop(double screenX, double screenY)
    {
        if (!_overviewVisible || _closed) return null;
        var position = AppWindow.Position;
        var point = new Point((screenX - position.X) / _scale, (screenY - position.Y) / _scale);
        var cards = OverviewDesktopButtons.Children.OfType<Border>().Select(card =>
            (Card: card, Bounds: card.TransformToVisual(Root)
                .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight)))).ToArray();
        foreach (var item in cards)
        {
            if (item.Bounds.Contains(point)) return item.Card.Tag as Guid?;
        }

        // Extend below the last visible row, but never into neighboring columns or above cards.
        if (cards.Length == 0) return null;
        var panel = OverviewDesktopPanel.TransformToVisual(Root)
            .TransformBounds(new Rect(0, 0, OverviewDesktopPanel.ActualWidth, OverviewDesktopPanel.ActualHeight));
        var lastBottom = cards.Max(item => item.Bounds.Bottom);
        foreach (var item in cards)
        {
            if (lastBottom - item.Bounds.Bottom <= 2 &&
                OverviewDropTargeting.IsBelowCard(point.X, point.Y, item.Bounds.Left, item.Bounds.Right,
                    Math.Max(lastBottom, panel.Bottom)))
                return item.Card.Tag as Guid?;
        }
        return null;
    }

    private TextBlock DesktopWindowLabel(string title) => new()
    {
        Text = title,
        FontSize = 11,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Foreground = (Brush)Root.Resources["GlazeBarTextSecondaryBrush"],
    };

    private Button MakeOverviewDesktopButton(FrameworkElement content)
    {
        var button = new Button
        {
            Content = content,
            Padding = new Thickness(9, 6, 9, 6),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(8),
            Style = (Style)Root.Resources["TopBarActionStyle"],
        };
        _overviewDesktopControls.Add(button);
        button.Click += (_, _) => InvokeOverviewDesktopButton(button);
        return button;
    }

    private void UpdateOverviewDesktopInput()
    {
        var down = OverlayWindow.IsLeftButtonDown();
        Button? hit = null;
        Border? hoveredCard = null;
        if (OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y) &&
            IsCursorOverElement(OverviewDesktopPanel, x, y))
        {
            hit = _overviewDesktopControls
                .LastOrDefault(button => IsCursorOverElement(button, x, y));
            if (!down)
                hoveredCard = OverviewDesktopButtons.Children.OfType<Border>()
                    .LastOrDefault(card => IsCursorOverElement(card, x, y));
        }

        var cardBody = hoveredCard?.Child is Grid grid && grid.Children.FirstOrDefault() == hit;
        SetOverviewHover(hoveredCard, !down && !cardBody ? hit : null);
        if (down == _overviewPointerDown) return;
        _overviewPointerDown = down;
        if (down)
        {
            _overviewDesktopPressed = hit;
        }
        else
        {
            var pressed = _overviewDesktopPressed;
            _overviewDesktopPressed = null;
            if (pressed is not null && pressed == hit)
            {
                InvokeOverviewDesktopButton(pressed);
            }
        }
    }

    private void InvokeOverviewDesktopButton(Button button)
    {
        var now = Environment.TickCount64;
        if (!_overviewVisible || !button.IsEnabled || button.Tag is not Action action ||
            (button == _lastOverviewDesktopButton && now - _lastOverviewDesktopClick < 120))
        {
            return;
        }

        _lastOverviewDesktopButton = button;
        _lastOverviewDesktopClick = now;
        action();
    }

    public void SetSuppressed(bool suppressed)
    {
        _suppressed = suppressed;
        if (suppressed)
        {
            _suppressedEdge.Reset(CursorAtTopEdge());
            _collapseAt = DateTimeOffset.MinValue;
        }
    }

    private void FocusSearchCore(bool clearText)
    {
        if (_closed || _hwnd == 0 || _overviewVisible || _movingWindow != 0) return;

        _windowSwitch.Allow();
        if (clearText) ViewModel.ClearSearch();
        ViewModel.CloseQuickSettings();
        ViewModel.CloseCalendar();
        RevealImmediately();

        if (_searchFocusPending ||
            SearchBox.FocusState != FocusState.Unfocused && OverlayWindow.IsActiveWindow(_hwnd))
            return;

        _searchFocusPending = true;
        var request = ++_searchFocusRequest;
        EnableInput();
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            if (_closed || request != _searchFocusRequest) return;
            _searchFocusPending = false;
            if (!_inputEnabled || !OverlayWindow.IsActiveWindow(_hwnd) ||
                ViewModel.QuickSettings.IsOpen || ViewModel.Calendar.IsOpen)
            {
                RestoreInput();
                return;
            }

            UpdateOverlayBounds();
            if (SearchBox.FocusState == FocusState.Unfocused && SearchBox.Focus(FocusState.Programmatic))
                SearchBox.Select(SearchBox.Text.Length, 0);
        }))
        {
            CancelSearchFocus();
            RestoreInput();
        }
    }

    private void CancelSearchFocus()
    {
        _searchFocusPending = false;
        _searchFocusRequest++;
    }


    private void ConfigureOverlay()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        AppWindow.IsShownInSwitchers = false;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: true);
        AppWindow.Changed += (_, change) =>
        {
            if (!_closed && (change.DidVisibilityChange || change.DidPresenterChange))
                OverlayWindow.EnsureToolWindowIsHiddenFromSwitchers(_hwnd);
        };
        OverlayWindow.SetNonActivating(_hwnd, true);

        ApplyBackdrop();
        UpdateOverlayBounds();
        OverlayWindow.ShowWithoutActivation(_hwnd);
        StartRevealWatch();
    }

    /// <summary>
    /// Раскладывает окно по целевому монитору во всю его ширину и увеличивает по высоте
    /// под панель результатов Glance или popover. В свёрнутом виде окно поднято вверх так,
    /// что над краем экрана остаётся только <see cref="PeekHeight"/> пикселей полосы.
    /// Рабочая область не резервируется.
    /// </summary>
    private void QueueOverlayBoundsUpdate()
    {
        if (_closed || _boundsUpdatePending)
        {
            return;
        }

        _boundsUpdatePending = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _boundsUpdatePending = false;
            UpdateOverlayBounds();
        });
    }

    private void UpdateOverlayBounds()
    {
        if (_closed || _hwnd == 0)
        {
            return;
        }

        var target = _monitorTarget.Target;
        var scale = target?.ScaleFactor ?? OverlayWindow.GetScaleFactor(_hwnd);
        _scale = scale <= 0 ? 1.0 : scale;

        // Значок просится в пикселях отображения: при масштабе 125 % и выше 16 DIP — это
        // больше 16 пикселей, и значок остаётся резким.
        ViewModel.SetIconScale(_scale);

        if (target is not null)
        {
            _screenLeft = target.Bounds.X;
            _screenTop = target.Bounds.Y;
            _screenWidth = Math.Max(1, target.Bounds.Width);
        }
        else
        {
            var bounds = DisplayArea.Primary.OuterBounds;
            _screenLeft = bounds.X;
            _screenTop = bounds.Y;
            _screenWidth = Math.Max(1, bounds.Width);
        }

        _popupMeasurements.Clear();
        var logicalHeight = LayoutPopupStack();
        var height = Math.Max(1, (int)Math.Round(logicalHeight * _scale));
        var resized = height != _windowHeightPx || _placement.Width != _screenWidth;
        _windowHeightPx = height;

        ApplyPlacement();
        UpdateWindowRegion();

        // MoveAndResize применяется асинхронно: маска, посчитанная до фактического
        // изменения размера, может не совпасть с новым прямоугольником окна, и тогда
        // стекло на мгновение заливает всю его площадь. Повторяем маску после раскладки.
        if (resized)
        {
            _ = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateWindowRegion);
        }
    }

    /// <summary>Применяет текущий прогресс выезда к положению окна.</summary>
    private void ApplyPlacement()
    {
        if (_hwnd == 0 || _screenWidth <= 0)
        {
            return;
        }

        var fullyHidden = _windowSwitch.Closing || !_heldOpen && _autoHide;

        // Окно поднимается ровно на ход полосы: открытый popover едет вместе с ней, но
        // остаётся на экране. Уезжать на высоту всего окна нельзя — тогда исчезал бы и
        // «Центр управления», а он должен только подняться чуть выше.
        var peek = fullyHidden ? 0 : PeekHeight;
        var hidden = (int)Math.Round((BarHeight - peek) * (1.0 - _reveal) * _scale);
        var placement = new RectInt32(_screenLeft, _screenTop - hidden, _screenWidth, _windowHeightPx);

        if (_quickAccess is not null)
        {
            var shownHeight = _nativeHiddenForHandoff ? 0 : Math.Max(0, (int)Math.Round(BarHeight * _scale) - hidden);
            _quickAccess.UpdateVisibleBar(new System.Drawing.Rectangle(_screenLeft, _screenTop, _screenWidth, shownHeight));
        }

        if (placement != _placement)
        {
            // Открытые панели Wi-Fi/Bluetooth следуют за полосой: полоса при скрытии уезжает
            // вверх за край экрана, поэтому панели сдвигаются на ту же величину вверх.
            var shift = _lastHidden - hidden;
            _lastHidden = hidden;
            if (placement.Width == _placement.Width && placement.Height == _placement.Height)
                AppWindow.Move(new PointInt32(placement.X, placement.Y));
            else
                AppWindow.MoveAndResize(placement);
            _placement = placement;
            if (shift != 0)
            {
                _networkPanel?.ShiftBy(shift);
                _bluetoothPanel?.ShiftBy(shift);
                ShiftUtilityPanels(shift);
                _languageToast?.ShiftBy(shift);
                _volumeToast?.ShiftBy(shift);
                foreach (var toast in _deviceToasts.Values) toast.ShiftBy(shift);
            }
        }
    }

    private int _lastHidden;

    /// <summary>Запускает таймер слежения за курсором.</summary>
    private static readonly TimeSpan InteractiveRevealInterval = TimeSpan.FromMilliseconds(16);
    private static readonly TimeSpan IdleRevealInterval = TimeSpan.FromMilliseconds(50);

    private void StartRevealWatch()
    {
        if (_revealWatch.IsEnabled)
        {
            return;
        }

        _revealWatch.Interval = IdleRevealInterval;
        _revealWatch.Tick -= OnRevealWatchTick;
        _revealWatch.Tick += OnRevealWatchTick;
        _revealWatch.Start();
    }

    /// <summary>
    /// Выезд и автосворачивание панели. Пока в фокусе чужая программа, панель полностью
    /// убирается за верхний край и выезжает только под курсор, оказавшийся у кромки экрана.
    /// </summary>
    private void OnRevealWatchTick(object? sender, object e)
    {
        if (_closed || _hwnd == 0) return;
        if (_taskViewBarVisible)
        {
            if (!_nativeHiddenForHandoff) OverlayWindow.KeepAbove(_hwnd, _taskViewOverviewHwnd);
            return;
        }

        if (Environment.TickCount64 >= _nextLanguageCheck)
        {
            _nextLanguageCheck = Environment.TickCount64 + 100;
            var culture = GlazeShell.Windows.SystemStatus.KeyboardLayoutProvider.GetForegroundCulture();
            if (culture is not null && culture.LCID != _lastLanguageId)
            {
                var showToast = _lastLanguageId.HasValue;
                _lastLanguageId = culture.LCID;
                var code = culture.TwoLetterISOLanguageName.ToUpperInvariant();
                ViewModel.KeyboardLanguage = code;
                if (showToast && !_windowSwitch.Pending && !_windowSwitch.Closing && _monitorTarget.Target is { } monitor)
                {
                    _languageToast ??= new LanguageToastWindow(_themes);
                    _languageToast.ShowLanguage(code, culture.NativeName, monitor, ToastTopDips(_languageToast.PopupBounds));
                }
            }
        }

        UpdateForegroundState();
        ObserveBarUnderlay();
        var bounds = new PixelRect(_screenLeft, _screenTop, _screenWidth, (int)Math.Round(BarHeight * _scale));
        var foreground = _foregroundHwnd;
        _autoHide = (_ownForeground && _hideInOwnProcess) ||
            (_foreignForeground && (_foregroundHwnd == 0 || ShellForeground.IsTaskSwitchUi(_foregroundHwnd))) ||
            PanelOcclusion.IntersectsWindow(bounds, _movingWindow, _movingBounds);
        var cursorAtEdge = CursorAtTopEdge();
        if (_suppressed && _suppressedEdge.Observe(cursorAtEdge)) _suppressed = false;
        var overHotZone = IsCursorOverHotZone(cursorAtEdge);

        // Окно в режиме без активации не получает нажатий в элементы, поэтому клик
        // по строке поиска распознаётся по глобальному состоянию кнопки мыши.
        var searchPointerDown = OverlayWindow.IsLeftButtonDown();
        var searchPointerPressed = searchPointerDown && !_searchPointerWasDown;
        _searchPointerWasDown = searchPointerDown;
        ObservePopupClick(searchPointerDown);
        if (searchPointerPressed && _movingWindow == 0 && !_overviewVisible && !_windowSwitch.Pending &&
            !_windowSwitch.Closing && !_inputEnabled && _reveal > 0.5 && IsCursorOverSearchBox())
        {
            FocusSearchCore(clearText: false);
        }

        if (_overviewVisible)
        {
            UpdateOverviewDesktopInput();
        }
        else if (_movingWindow == 0 && overHotZone && !_windowSwitch.Pending && !_windowSwitch.Closing)
        {
            UpdateStatusHover();
        }

        if (HasPopupLayoutWork() && Math.Round(LayoutPopupStack() * _scale) != _windowHeightPx)
        {
            QueueOverlayBoundsUpdate();
        }
        if (_windowSwitch.Pending)
        {
            SetRevealWatchInterval(interactive: false);
            return;
        }
        var closing = _windowSwitch.ShouldStayHidden(cursorAtEdge, _autoHide || _movingWindow != 0 ? 0 : foreground);
        if (!_overviewVisible && !closing && OverviewDesktops.Visibility == Visibility.Collapsed)
        {
            SearchHit.Visibility = Visibility.Visible;
        }

        var now = DateTimeOffset.UtcNow;
        var pinned = IsPinnedOpen();
        var target = 0.0;

        if (_movingWindow != 0)
        {
            // Only the snap picker overrides actual window overlap during a drag.
            target = _moveZonesVisible || _overviewVisible || pinned || _heldOpen || !_autoHide ? 1 : 0;
        }
        else if (_overviewVisible || pinned || _heldOpen || overHotZone)
        {
            _collapseAt = now + CollapseDelay;
            target = 1.0;
        }
        else if (now < _collapseAt)
        {
            // Панель недавно вызвана клавишей Windows (или курсором): пока идёт удержание,
            // она видна и в чужом приложении, и при автоскрытии внутри Glaze Shell.
            target = 1.0;
        }
        else if (!_autoHide)
        {
            target = 1.0;
        }

        if (closing)
        {
            _collapseAt = DateTimeOffset.MinValue;
        }
        SetRevealTarget(closing ? 0 : _movingWindow != 0 && _moveZonesVisible ? 1 :
            _desktopForeground && !_autoHide ? 1 :
            !_overviewVisible && _suppressed && _autoHide ? 0 : target);
        ApplyPlacement();

        SetRevealWatchInterval(_movingWindow != 0 || _overviewVisible || overHotZone || HasDismissiblePopup);

        // Полностью убранная полоса не должна удерживать клавиатуру: иначе после ухода
        // в чужое приложение фокус оставался бы у скрытого окна. Открытый popover — другое
        // дело: он остаётся на экране, когда полоса уехала, и должен принимать нажатия.
        if (_reveal <= 0 &&
            _inputEnabled &&
            !IsPinnedOpen() &&
            !ViewModel.QuickSettings.IsOpen &&
            !ViewModel.Calendar.IsOpen)
        {
            if (SearchBox is { FocusState: not FocusState.Unfocused })
            {
                _ = ClockButton.Focus(FocusState.Programmatic);
            }

            _inputEnabled = false;
            OverlayWindow.SetNonActivating(_hwnd, true);
        }
    }

    /// <summary>
    /// Следит за активным окном. Трекер окон пропускает собственный процесс, поэтому
    /// возврат в Glaze Shell по событиям не виден: смена активного окна читается напрямую.
    /// Сравнение дешёвое (один вызов Win32), полное чтение окна выполняется только при смене.
    /// </summary>
    private static bool IsStartMenuOpen => (Application.Current as App)?.IsStartMenuOpen == true;

    private void UpdateForegroundState()
    {
        if (!OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId))
        {
            ObserveShelfForeground(0, 0);
            if (_desktopForeground || IsStartMenuOpen)
            {
                return;
            }

            _foregroundHwnd = 0;
            // Во время свайпа или переключения задач активного окна может не быть вовсе.
            // Это не рабочий стол: панель убирается, иначе она висит поверх представления
            // задач, пока Windows не выберет новое окно.
            ApplyForegroundState(own: false, foreign: true);
            return;
        }

        ObserveShelfForeground(hwnd, processId);
        if (processId == _ownProcessId && SwitcherExcludedWindow.IsExcluded(hwnd))
        {
            if (!OverlayWindow.IsPresentedWindow(_foregroundHwnd))
            {
                _foregroundHwnd = 0;
                ApplyForegroundState(own: false, foreign: false);
            }
            return;
        }
        if (hwnd == _foregroundHwnd)
        {
            return;
        }

        if (Application.Current is App app && (app.IsStartMenuWindow(hwnd) ||
            (_desktopForeground && processId == _ownProcessId && app.IsPanelWindow(hwnd)) ||
            (processId != _ownProcessId && app.IsReplacedSystemMenu(processId))))
        {
            return;
        }

        ViewModel.RefreshForeground();

        _foregroundHwnd = hwnd;
        _desktopForeground = (Application.Current as App)?.IsDesktopWindow(hwnd, processId) == true;
        var own = !_desktopForeground && processId == _ownProcessId;
        var foreign = !_desktopForeground && !own && !ShellForeground.IsDesktopOrShellUi(hwnd, processId);

        ApplyForegroundState(own, foreign);
    }

    /// <summary>
    /// Применяет классификацию активного окна. Уход в чужое приложение или потерю фокуса
    /// панель убирает сразу, без 350 мс ожидания. Заодно снимается ввод: иначе панель
    /// оставалась бы активной и «залипала» открытой.
    /// </summary>
    private void ApplyForegroundState(bool own, bool foreign)
    {
        if (own == _ownForeground && foreign == _foreignForeground)
        {
            return;
        }

        _ownForeground = own;
        _foreignForeground = foreign;

        // Активное окно сменилось — сменился и фон под панелью: подписи пересчитываются
        // под него. Уход в чужое приложение и возврат на рабочий стол — это как раз те
        // переходы, когда под прозрачной панелью оказывается другое содержимое.
        QueueGlassTextRefresh();

        if (foreign)
        {
            _collapseAt = DateTimeOffset.UtcNow;
            _previousForegroundHwnd = 0;

            if (_inputEnabled)
            {
                _inputEnabled = false;
                OverlayWindow.SetNonActivating(_hwnd, true);
            }
        }

        // Высота «кромки» в покое зависит от режима, поэтому положение пересчитывается,
        // даже если прогресс выезда не менялся.
        ApplyPlacement();
    }

    /// <summary>
    /// Курсор в «горячей зоне» у верхней кромки экрана. Зона считается в экранных координатах
    /// и от состояния выезда не зависит: полностью скрытая панель иначе не могла бы
    /// вызваться курсором.
    /// </summary>
    private bool? CursorAtTopEdge()
    {
        if (_screenWidth <= 0 || !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y)) return null;

        return PanelEdgeReveal.ContainsHorizontalEdge(x, y, _screenLeft, _screenWidth, _screenTop,
            bottom: false, PanelEdgeReveal.ZonePixels(_scale));
    }

    private bool IsCursorOverHotZone(bool? cursorAtEdge)
    {
        if (cursorAtEdge == true) return true;
        if ((_autoHide && _reveal < 0.5) || !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y))
            return false;

        return PanelEdgeReveal.ContainsHorizontalEdge(x, y, _screenLeft, _screenWidth, _screenTop,
            bottom: false, Math.Max(1, (int)Math.Round(BarHeight * _scale)));
    }

    /// <summary>
    /// Курсор над строкой поиска. Границы берутся из разметки, поэтому клик срабатывает
    /// ровно по видимому полю, а не по полосе панели целиком.
    /// </summary>
    private bool IsCursorOverSearchBox()
    {
        return SearchHit.Visibility == Visibility.Visible &&
            OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y) &&
            IsCursorOverElement(SearchHit, x, y);
    }


    /// <summary>
    /// Курсор над значком громкости. Наведение показывается той же плашкой, что и смена
    /// уровня: окно неактивирующее и события указателя в элементы не приходят, поэтому
    /// область значка проверяется раз в кадр по экранным координатам курсора.
    /// </summary>
    private void UpdateStatusHover()
    {
        if (_reveal <= 0.5 || !OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y))
        {
            return;
        }

        var point = new PointInt32(x, y);
        var now = Environment.TickCount64;
        if (_lastStatusHoverPoint == point && now < _nextStatusHoverRefresh)
        {
            return;
        }

        _lastStatusHoverPoint = point;
        _nextStatusHoverRefresh = now + 125;
        UpdateDeviceHover(x, y);
    }

    /// <summary>
    /// Курсор над элементом полосы. Область считается в экранных координатах: окно
    /// неактивирующее, события указателя в элементы не приходят, поэтому наведение
    /// проверяется по положению курсора раз в кадр.
    /// </summary>
    private bool IsCursorOverElement(FrameworkElement? element, int x, int y)
    {
        if (element is null ||
            element.ActualWidth <= 0 ||
            element.ActualHeight <= 0 ||
            element.Visibility != Visibility.Visible)
        {
            return false;
        }

        var bounds = element
            .TransformToVisual(null)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

        var left = (int)Math.Round(bounds.X * _scale);
        var top = (int)Math.Round(bounds.Y * _scale);
        var right = (int)Math.Round((bounds.X + bounds.Width) * _scale);
        var bottom = (int)Math.Round((bounds.Y + bounds.Height) * _scale);

        return x >= left && x < right && y >= top && y < bottom;
    }

    /// <summary>
    /// Наведение на секцию заряда устройств показывает плашку. Пока устройств немного,
    /// плашка своя у каждого значка; когда строка свернулась в один значок, плашка
    /// показывает список всех устройств.
    /// </summary>
    private DeviceToastWindow GetDeviceToast(string id)
    {
        if (!_deviceToasts.TryGetValue(id, out var toast))
        {
            toast = new DeviceToastWindow(_themes);
            _deviceToasts.Add(id, toast);
        }

        return toast;
    }

    private void UpdateDeviceHover(int x, int y)
    {
        if (!ViewModel.HasDevices || _monitorTarget.Target is not { } monitor)
        {
            return;
        }

        if (ViewModel.DevicesCollapsed)
        {
            if (IsCursorOverElement(CollapsedDevicesIcon, x, y))
            {
                var toast = GetDeviceToast(string.Empty);
                toast.ShowDevices(
                    ViewModel.Devices,
                    monitor,
                    GetIconCenterX(CollapsedDevicesIcon),
                    ToastTopDips(toast.PopupBounds));
            }

            return;
        }

        if (DeviceIconUnderCursor(x, y) is not { } hit)
        {
            return;
        }

        var deviceToast = GetDeviceToast(hit.Device.Id);
        deviceToast.ShowDevice(hit.Device, monitor, hit.CenterX, ToastTopDips(deviceToast.PopupBounds));
    }

    /// <summary>
    /// Значок устройства под курсором и его центр по X в физических пикселях экрана.
    /// Контейнеры строки запрашиваются у генератора: разметка значка задана шаблоном,
    /// и его положение зависит от раскладки.
    /// </summary>
    private (DeviceRowViewModel Device, int CenterX)? DeviceIconUnderCursor(int x, int y)
    {
        var devices = ViewModel.VisibleDevices;

        for (var index = 0; index < devices.Count; index++)
        {
            if (DeviceIcons.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container ||
                !IsCursorOverElement(container, x, y))
            {
                continue;
            }

            return (devices[index], GetIconCenterX(container));
        }

        return null;
    }


    /// <summary>
    /// Поиск или открытый popover удерживают панель раскрытой. Пока у окна есть ввод,
    /// панель тоже не сворачивается: иначе фокус в пустом поле поиска сразу терялся бы.
    /// Исключение — «Центр управления» при включённой настройке
    /// <see cref="Core.Models.UserSettings.TopBarHidesWithQuickSettings"/>: тогда полоса
    /// закрывается по обычным правилам, а popover остаётся на экране и поднимается
    /// вместе с полосой.
    /// </summary>
    private bool IsPinnedOpen()
    {
        var quickSettings = ViewModel.QuickSettings.IsOpen;
        var quickSettingsHoldsBar = quickSettings && !_topBarHidesWithQuickSettings;

        return (ViewModel.HasQuery || ViewModel.HasResults || ViewModel.Calendar.IsOpen || quickSettingsHoldsBar || UtilityPanelHoldsTopBar || _runningAppMenu is not null) ||
            (_inputEnabled && !(quickSettings && _topBarHidesWithQuickSettings));
    }

    /// <summary>Мгновенно раскрывает панель.</summary>
    private void RevealImmediately()
    {
        if (!RestoreNativePanelForReveal()) return;

        _revealMotion.Stop();
        _reveal = 1;
        _revealTarget = 1;
        _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
        ApplyPlacement();
    }

    private void SetRevealTarget(double target)
    {
        if (_nativeHiddenForHandoff && (target <= 0 || !RestoreNativePanelForReveal())) return;

        if (_themes.ReduceMotion)
        {
            _revealMotion.Stop();
            _reveal = _revealTarget = target;
            ApplyPlacement();
            return;
        }
        if (_revealMotion.IsRunning && _revealTarget == target) return;
        _revealTarget = target;
        if (_reveal == target) return;
        _revealFrom = _reveal;
        _revealStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        _revealMotion.Start();
    }

    private void RenderReveal()
    {
        if (_reveal != _revealTarget)
        {
            var duration = _revealTarget > _revealFrom ? 300 : PanelSwitchState.CloseMilliseconds;
            var progress = _themes.ReduceMotion ? 1 : UiFrameLoop.Progress(_revealStarted, duration);
            _reveal = progress >= 1 ? _revealTarget :
                _revealFrom + (_revealTarget - _revealFrom) * UiFrameLoop.Ease(progress);
            ApplyPlacement();
        }
        if (_reveal == _revealTarget) _revealMotion.Stop();
    }

    private void HoldRevealed() => _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;

    /// <summary>
    /// Измеряет всплывающую панель, пока её строка сетки ещё не получила высоту. Видимость
    /// принудительно включается на время замера: свёрнутый элемент сообщил бы нулевой размер,
    /// а окно осталось бы высотой в одну строку.
    /// </summary>
    private static double MeasurePanelHeight(FrameworkElement panel, double width)
    {
        panel.Measure(new Size(Math.Max(1, width), double.PositiveInfinity));
        return panel.DesiredSize.Height;
    }

    /// <summary>
    /// Вырезает из окна полосу во всю ширину со скруглённым низом и всплывающие панели.
    /// Окно панели шире и выше её содержимого, поэтому без этой маски раскрытые результаты
    /// поиска и popover выглядели бы прямоугольником во весь экран с фоном Mica.
    /// </summary>
    private void UpdateWindowRegion()
    {
        if (_closed)
        {
            return;
        }
        if (_hwnd == 0 || !OverlayWindow.TryGetClientSize(_hwnd, out var clientWidth, out _))
        {
            return;
        }

        var scale = _scale <= 0 ? 1.0 : _scale;
        var barHeight = Math.Max(1, (int)Math.Round(BarHeight * scale));
        var barRadius = (int)Math.Round(BarRadius * scale);
        var panelRadius = (int)Math.Round(PanelRadius * scale);
        var regions = new List<PixelRegion>(3);

        // Область окна обрезает всё содержимое, включая рамку панели, а край области
        // в GDI всегда ступенчатый: скругление радиусом 32 DIP даёт ступеньки шириной
        // в несколько пикселей. Раздувая область на пару пикселей, мы уводим её край
        // за пределы нарисованной рамки — видимой границей становится гладкая дуга
        // XAML, а в получившемся зазоре остаётся только лёгкое размытие рабочего стола.
        var regionBleed = Math.Max(1, (int)Math.Round(2 * scale));

        if (ResultsPanel.Visibility == Visibility.Visible)
        {
            AddRegion(ResultsPanel, panelRadius);
        }

        if (QuickSettingsPanel.Visibility == Visibility.Visible)
        {
            AddRegion(QuickSettingsPanel, panelRadius);
        }
        if (MoveLayoutPanel.Visibility == Visibility.Visible) AddRegion(MoveLayoutPanel, panelRadius);

        if (CalendarPanel.Visibility == Visibility.Visible)
        {
            AddRegion(CalendarPanel, panelRadius);
        }

        if (OverviewDesktopPanel.Visibility == Visibility.Visible)
        {
            AddRegion(OverviewDesktopPanel, (int)Math.Ceiling(OverviewDesktopPanel.CornerRadius.BottomLeft * scale));
        }

        var bar = new PixelRect(-regionBleed, 0, clientWidth + regionBleed * 2, barHeight + regionBleed);
        var radius = barRadius + regionBleed;
        if (_appliedBarRegion != bar || _appliedBarRadius != radius || !_appliedPopupRegions.SequenceEqual(regions))
        {
            if (OverlayWindow.ApplyBottomRoundedRegions(_hwnd, bar, radius, regions))
            {
                _appliedBarRegion = bar;
                _appliedBarRadius = radius;
                _appliedPopupRegions.Clear();
                _appliedPopupRegions.AddRange(regions);
            }
        }

        void AddRegion(FrameworkElement element, int radius)
        {
            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return;
            }

            var elementBounds = element.TransformToVisual(Root).TransformBounds(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight));

            var left = (int)Math.Round(elementBounds.X * scale);
            var translation = (element.RenderTransform as CompositeTransform)?.TranslateY ?? 0;
            var top = (int)Math.Round((element == OverviewDesktopPanel ? OverviewDesktopPanel.Margin.Top : elementBounds.Y - translation) * scale);
            var width = (int)Math.Round(elementBounds.Width * scale);
            var height = (int)Math.Round(element.ActualHeight * scale);

            // Панель результатов примыкает к полосе верхней стороной: там скругление
            // срезается, чтобы стекло шло непрерывно от плашки в окно. У «Центра
            // управления» и календаря между полосой и панелью есть зазор, поэтому
            // верхние углы остаются скруглёнными — иначе над панелью появлялся бы
            // прямой торец. Примыкание определяется в пикселях окна: панель начинается
            // выше низа полосы.
            var attachedToBar = top <= barHeight + regionBleed;

            // Область раздувается наружу по нормали: прямоугольник расширяется на
            // столько же, на сколько увеличивается радиус. Край области уходит за
            // нарисованную рамку, и ступеньки GDI больше не режут её дугу.
            var inflated = new PixelRect(
                left - regionBleed,
                Math.Max(0, top - regionBleed),
                width + (regionBleed * 2),
                height + (regionBleed * 2));

            regions.Add(new PixelRegion(inflated, radius + regionBleed));
            if (element == OverviewDesktopPanel)
            {
                // Draw one continuous backdrop through the native region and round the shoulders.
                var shoulder = Math.Min((int)Math.Round(8 * scale), inflated.Height);
                var seam = Math.Max(inflated.Y, barHeight - 1);
                for (var row = 0; row < shoulder && seam + row < inflated.Y + inflated.Height; row++)
                {
                    var side = shoulder - (int)Math.Sqrt(shoulder * shoulder - (shoulder - row) * (shoulder - row));
                    regions.Add(new PixelRegion(new PixelRect(inflated.X - side, seam + row,
                        inflated.Width + side * 2, 1), 0));
                }
            }

            if (attachedToBar)
            {
                // Срезаем скругление сверху только у примкнутой панели: полоса идёт
                // непрерывно в окно, отдельного острова с прямым торцом не возникает.
                var bandHeight = Math.Min(radius + regionBleed, inflated.Height);

                if (bandHeight > 0)
                {
                    regions.Add(new PixelRegion(new PixelRect(inflated.X, inflated.Y, inflated.Width, bandHeight), 0));
                }
            }
        }
    }

    /// <summary>
    /// Клик по строке поиска временно разрешает активацию окна, чтобы поле получило фокус
    /// ввода. Остальное время окно не перехватывает фокус активного приложения.
    /// </summary>
    private void OnSearchPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Клик не должен стирать уже набранный запрос: очистка — только по Ctrl K.
        if (!e.GetCurrentPoint(SearchHit).Properties.IsLeftButtonPressed) return;
        if (DispatcherQueue.HasThreadAccess)
        {
            FocusSearchCore(clearText: false);
            return;
        }

        _ = DispatcherQueue.TryEnqueue(() => FocusSearchCore(clearText: false));
    }

    /// <summary>
    /// Поиск в фокусе: панель удерживается раскрытой и не сворачивается, пока пользователь
    /// печатает, даже если курсор ушёл с полосы.
    /// </summary>
    private void OnSearchGotFocus(object sender, RoutedEventArgs e) => HoldRevealed();

    private void UpdateSearchPlaceholder()
    {
        if (VisualTreeHelper.GetChildrenCount(SearchBox) > 0 &&
            VisualTreeHelper.GetChild(SearchBox, 0) is FrameworkElement templateRoot &&
            templateRoot.FindName("PlaceholderTextContentPresenter") is UIElement placeholder)
        {
            placeholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnSearchLostFocus(object sender, RoutedEventArgs e)
    {
        // Режим без активации возвращается, когда клавиатура панели больше не нужна:
        // иначе после закрытия поиска окно продолжало бы забирать фокус у приложения.
        _ = DispatcherQueue.TryEnqueue(RestoreInput);

        if (!string.IsNullOrWhiteSpace(ViewModel.SearchText))
        {
            return;
        }

        ViewModel.ClearSearch();
        _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
    }

    /// <summary>
    /// Включает ввод: снимает <c>WS_EX_NOACTIVATE</c>, выводит окно на передний план и
    /// передаёт ему клавиатуру. Окно показано без активации, а система запрещает фоновому
    /// процессу менять активное окно — поэтому одного <c>Activate()</c> недостаточно, и
    /// <see cref="OverlayWindow.ActivateForInput"/> присоединяет очереди ввода.
    /// </summary>
    private void EnableInput()
    {
        CloseUtilityPanels();
        _networkPanel?.ClosePanel(immediate: true);
        _bluetoothPanel?.ClosePanel(immediate: true);
        if (_hwnd == 0)
        {
            return;
        }

        // Запоминаем активное окно до активации панели: после закрытия popover фокус
        // возвращается ему, иначе foreground остаётся у панели, она считается «своей»
        // и больше не прячется при работе в другом приложении.
        if (!_inputEnabled &&
            OverlayWindow.TryGetForegroundWindow(out var foreground, out _) &&
            foreground != _hwnd)
        {
            _previousForegroundHwnd = foreground;
        }

        _inputEnabled = true;
        OverlayWindow.SetNonActivating(_hwnd, false);
        _ = OverlayWindow.ActivateForInput(_hwnd);
    }

    /// <summary>
    /// Возвращает окну режим без активации, если ввод больше не используется: строка поиска
    /// не в фокусе и ни один popover не открыт. Иначе панель оставалась бы активным окном
    /// поверх чужой программы и забирала бы у неё клавиатуру.
    /// </summary>
    private void RestoreInput()
    {
        if (_closed)
        {
            return;
        }
        if (_hwnd == 0 || _searchFocusPending || ViewModel.HasQuery ||
            ViewModel.QuickSettings.IsOpen || ViewModel.Calendar.IsOpen ||
            UtilityPanelOpen || _runningAppMenu is not null || _networkPanel?.IsOpenOrOpening == true || _bluetoothPanel?.IsOpenOrOpening == true)
        {
            return;
        }

        if (SearchBox is { FocusState: not FocusState.Unfocused })
        {
            return;
        }

        _inputEnabled = false;
        OverlayWindow.SetNonActivating(_hwnd, true);

        var previous = _previousForegroundHwnd;
        _previousForegroundHwnd = 0;

        if (previous != 0 && OverlayWindow.IsActiveWindow(_hwnd))
        {
            OverlayWindow.RestoreForegroundWindow(previous);
        }
    }

    /// <summary>
    /// Клик по правому pill открывает «Центр управления» (D1): окно разрешает активацию,
    /// потому что в popover есть ползунок и другие элементы управления. Клик по индикаторам
    /// сети и Bluetooth открывает их собственные панели.
    /// </summary>
    private void OnNetworkClick(object sender, RoutedEventArgs e) => ToggleNetworkPanel();

    private void OnBluetoothClick(object sender, RoutedEventArgs e) => ToggleBluetoothPanel();

    private void OnVolumeClick(object sender, RoutedEventArgs e) => OnMixerClick();

    private void OnControlCenterClick(object sender, RoutedEventArgs e) => ToggleQuickSettingsFromAnchor();

    private void ToggleQuickSettingsFromAnchor()
    {
        if (!ViewModel.QuickSettings.IsOpen)
        {
            ViewModel.CloseCalendar();
            EnableInput();
            ViewModel.ClearSearch();
        }
        ViewModel.ToggleQuickSettings();
        HoldRevealed();
    }

    /// <summary>
    /// Аппаратная клавиша громкости перехвачена: уровень меняется через Core Audio, а
    /// рядом появляется собственная плашка. Возвращает <see langword="false"/>, если
    /// запрос принять нельзя, и тогда клавишу обрабатывает Windows.
    /// </summary>
    public bool HandleVolumeKey(VolumeKeyAction action)
    {
        if (_closed)
        {
            return false;
        }

        return DispatcherQueue.TryEnqueue(() => ApplyVolumeKey(action));
    }

    private void ApplyVolumeKey(VolumeKeyAction action)
    {
        if (_closed)
        {
            return;
        }

        var applied = action switch
        {
            VolumeKeyAction.Up => ViewModel.QuickSettings.TryAdjustVolume(VolumeStep),
            VolumeKeyAction.Down => ViewModel.QuickSettings.TryAdjustVolume(-VolumeStep),
            VolumeKeyAction.Mute => ViewModel.QuickSettings.TryToggleMute(),
            _ => false,
        };

        if (!applied)
        {
            return;
        }

        // Плашка встаёт под открытой панелью, поэтому её можно показывать и при
        // раскрытом «Центре управления»: она не перекрывает popover.
        ShowVolumeToast();
    }

    private void ShowVolumeToast()
    {
        if (_audioMixer.IsOpenOrOpening) return;
        if (_closed || _monitorTarget.Target is not { } monitor)
        {
            return;
        }

        _volumeToast ??= new VolumeToastWindow(_themes);
        _volumeToast.ShowVolume(
            (int)Math.Round(ViewModel.QuickSettings.VolumePercent),
            ViewModel.QuickSettings.IsMuted,
            ViewModel.QuickSettings.VolumeGlyph,
            monitor,
            ToastTopDips(_volumeToast.PopupBounds));
    }

    private void OnStatusPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Клик по часам открывает календарь (D4), а не «Центр управления».
        if (IsWithin(e.OriginalSource as DependencyObject, ClockButton))
        {
            return;
        }

        if (IsWithin(e.OriginalSource as DependencyObject, NetworkButton))
        {
            return;
        }

        if (IsWithin(e.OriginalSource as DependencyObject, BluetoothButton))
        {
            return;
        }

        if (IsWithin(e.OriginalSource as DependencyObject, VolumeButton) ||
            IsWithin(e.OriginalSource as DependencyObject, ControlCenterButton))
        {
            return;
        }

        ToggleQuickSettingsFromAnchor();
    }

    /// <summary>
    /// Клавиатурная активация правого pill (доступность, I5): то же действие, что и по клику.
    /// Pill — обычная рамка, поэтому Enter и пробел обрабатываются вручную.
    /// </summary>
    private void OnStatusKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (IsWithin(e.OriginalSource as DependencyObject, NetworkButton) ||
            IsWithin(e.OriginalSource as DependencyObject, BluetoothButton) ||
            IsWithin(e.OriginalSource as DependencyObject, VolumeButton) ||
            IsWithin(e.OriginalSource as DependencyObject, ControlCenterButton))
        {
            return;
        }

        if (e.Key is not (VirtualKey.Enter or VirtualKey.Space))
        {
            return;
        }

        // Фокус на часах: Enter/Space открывает календарь, а не «Центр управления».
        if (IsWithin(e.OriginalSource as DependencyObject, ClockButton))
        {
            return;
        }

        e.Handled = true;
        if (!e.KeyStatus.WasKeyDown) ToggleQuickSettingsFromAnchor();
    }

    /// <summary>
    /// Клик по часам открывает или закрывает popover календаря (D4). Окно разрешает
    /// активацию, потому что в popover есть кнопки перелистывания и перехода к сегодня.
    /// </summary>
    private void OnClockClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Calendar.IsOpen)
        {
            ViewModel.CloseQuickSettings();
            ViewModel.ClearSearch();
            EnableInput();
        }
        ViewModel.ToggleCalendar();
        HoldRevealed();
    }

    /// <summary>Проверяет, находится ли элемент внутри контейнера (учёт вложенных текстов и иконок).</summary>
    private static bool IsWithin(DependencyObject? source, DependencyObject container)
    {
        while (source is not null)
        {
            if (ReferenceEquals(source, container))
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private void OnToggleMute(object sender, RoutedEventArgs e) => ViewModel.QuickSettings.ToggleMute();

    private void ToggleNetworkPanel()
    {
        // Панели создаются один раз на сессию и прогреваются вне экрана: Acrylic
        // подключается до показа, поэтому прозрачность совпадает с верхней полосой
        // с первого кадра, а не после перерисовки.

        var panel = EnsureNetworkPanel();
        if (panel.IsOpenOrOpening)
        {
            panel.ClosePanel();
            return;
        }

        CloseInlineStatusPanels();
        _bluetoothPanel?.ClosePanel(immediate: true);
        _ = panel.ShowNearIconAsync(
            GetIconCenterX(NetworkIcon),
            StatusPopupTop(),
            _screenLeft,
            _screenWidth,
            _scale);
    }

    private void ToggleBluetoothPanel()
    {
        var panel = EnsureBluetoothPanel();
        if (panel.IsOpenOrOpening)
        {
            panel.ClosePanel();
            return;
        }

        CloseInlineStatusPanels();
        _networkPanel?.ClosePanel(immediate: true);
        _ = panel.ShowNearIconAsync(
            GetIconCenterX(BluetoothIcon),
            StatusPopupTop(),
            _screenLeft,
            _screenWidth,
            _scale);
    }

    /// <summary>Окно панели Wi-Fi, созданное при старте и готовое к показу.</summary>
    private void CloseInlineStatusPanels()
    {
        CloseUtilityPanels();
        CancelSearchFocus();
        ViewModel.CloseQuickSettings();
        ViewModel.CloseCalendar();
        ViewModel.ClearSearch();
    }

    private int StatusPopupTop() => _screenTop - _lastHidden + (int)Math.Round((BarHeight + PopupGap) * _scale);

    private NetworkPanelWindow EnsureNetworkPanel()
    {
        if (_networkPanel is { } existing)
        {
            return existing;
        }

        var panel = new NetworkPanelWindow(_themes);
        _networkPanel = panel;
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(_networkPanel, panel))
            {
                _networkPanel = null;
            }
        };

        return panel;
    }

    /// <summary>Окно панели Bluetooth, созданное при старте и готовое к показу.</summary>
    private BluetoothPanelWindow EnsureBluetoothPanel()
    {
        if (_bluetoothPanel is { } existing)
        {
            return existing;
        }

        var panel = new BluetoothPanelWindow(_themes);
        _bluetoothPanel = panel;
        panel.Closed += (_, _) =>
        {
            if (ReferenceEquals(_bluetoothPanel, panel))
            {
                _bluetoothPanel = null;
            }
        };

        return panel;
    }

    /// <summary>
    /// Прогревает скрытые панели по одной, чтобы их XAML и фон не забирали один
    /// кадр у запуска оболочки. По клику панели всё равно готовятся сразу.
    /// </summary>
    private void QueueSystemPanelWarmup()
    {
        if (_closed || _panelWarmupStarted) return;
        _panelWarmupStarted = true;
        _panelWarmup = DispatcherQueue.CreateTimer();
        _panelWarmup.Interval = TimeSpan.FromMilliseconds(85);
        _panelWarmup.Tick += WarmNextSystemPanel;
        _panelWarmup.Start();
    }

    private void WarmNextSystemPanel(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (_closed || _revealMotion.IsRunning || HasPopupLayoutWork() || UtilityPanelOpen ||
            _networkPanel?.IsOpenOrOpening == true || _bluetoothPanel?.IsOpenOrOpening == true)
        {
            return;
        }

        switch (_nextPanelWarmup++)
        {
            case 0: _ = EnsureNetworkPanel().PrepareAsync(_scale); break;
            case 1: _ = EnsureBluetoothPanel().PrepareAsync(_scale); break;
            case 2: _ = _quickAccess.PrepareAsync(_scale); break;
            case 3: _ = _clockTools.PrepareAsync(_scale); break;
            case 4: _ = _audioMixer.PrepareAsync(_scale); break;
            case 5: (_volumeToast ??= new VolumeToastWindow(_themes)).Prewarm(_scale); break;
            case 6: GetDeviceToast(string.Empty).Prewarm(_scale); break;
            case 7:
                (_languageToast ??= new LanguageToastWindow(_themes)).Prewarm(_scale);
                StopSystemPanelWarmup();
                break;
        }
    }

    private void StopSystemPanelWarmup()
    {
        if (_panelWarmup is not { } timer) return;
        timer.Stop();
        timer.Tick -= WarmNextSystemPanel;
        _panelWarmup = null;
    }

    private const double PopupGap = 8;
    private double _nextPopupTopDips = BarHeight + PopupGap;

    private int NextPopupTop()
    {
        _ = LayoutPopupStack();
        return _screenTop - _lastHidden + (int)Math.Round(_nextPopupTopDips * _scale);
    }

    private double ToastTopDips(RectInt32? current) =>
        current is { } bounds ? (bounds.Y - _screenTop) / _scale : _nextPopupTopDips - _lastHidden / _scale;

    private void SetRevealWatchInterval(bool interactive)
    {
        var interval = interactive ? InteractiveRevealInterval : IdleRevealInterval;
        if (_revealWatch.Interval != interval)
        {
            _revealWatch.Interval = interval;
        }
    }

    private bool HasPopupLayoutWork()
    {
        if (_popupOrder.Count != 0 || _overviewVisible || _moveZonesVisible || ViewModel.HasResults ||
            ViewModel.QuickSettings.IsOpen || ViewModel.Calendar.IsOpen ||
            UtilityPanelPresented || _networkPanel?.IsPresented == true || _bluetoothPanel?.IsPresented == true ||
            _volumeToast?.PopupBounds is not null || _languageToast?.PopupBounds is not null)
        {
            return true;
        }

        foreach (var toast in _deviceToasts.Values)
        {
            if (toast.PopupBounds is not null)
            {
                return true;
            }
        }
        return false;
    }

    private bool HasOtherPrimaryPopup(FrameworkElement closing)
    {
        if (closing != CalendarPanel && closing != QuickSettingsPanel && closing != ResultsPanel) return false;
        return (closing != CalendarPanel && ViewModel.Calendar.IsOpen) ||
               (closing != QuickSettingsPanel && ViewModel.QuickSettings.IsOpen) ||
               (closing != ResultsPanel && ViewModel.HasQuery) ||
               UtilityPanelOpen || _networkPanel?.IsOpenOrOpening == true || _bluetoothPanel?.IsOpenOrOpening == true;
    }

    private double LayoutPopupStack()
    {
        var active = _activePopups;
        active.Clear();
        if (_overviewVisible) active.Add(OverviewDesktopPanel);
        if (_moveZonesVisible) active.Add(MoveLayoutPanel);
        if (ViewModel.HasQuery) active.Add(ResultsPanel);
        if (ViewModel.QuickSettings.IsOpen) active.Add(QuickSettingsPanel);
        if (ViewModel.Calendar.IsOpen) active.Add(CalendarPanel);
        if (_networkPanel is { IsPresented: true, IsOpenOrOpening: true } network) active.Add(network);
        if (_bluetoothPanel is { IsPresented: true, IsOpenOrOpening: true } bluetooth) active.Add(bluetooth);
        AppendUtilityPanels(active);
        if (_volumeToast is { PopupBounds: not null } volume) active.Add(volume);
        if (_languageToast is { PopupBounds: not null } language) active.Add(language);
        foreach (var toast in _deviceToasts.Values)
        {
            if (toast.PopupBounds is not null) active.Add(toast);
        }

        for (var i = _popupOrder.Count - 1; i >= 0; i--)
        {
            var popup = _popupOrder[i];
            if (active.Contains(popup))
            {
                continue;
            }

            if (popup is FrameworkElement inline && !_themes.ReduceMotion && !HasOtherPrimaryPopup(inline))
            {
                if (_closingInlinePanels.Add(inline))
                {
                    inline.IsHitTestVisible = false;
                    void CloseInline()
                    {
                        _closingInlinePanels.Remove(inline);
                        _popupOrder.Remove(inline);
                        inline.Visibility = Visibility.Collapsed;
                        ForgetInlineHeight(inline);
                        if (inline == OverviewDesktopPanel)
                        {
                            SetSharedDesktopSurface(_taskViewBarVisible);
                        }
                        QueueOverlayBoundsUpdate();
                    }

                    if (inline == MoveLayoutPanel) MoveLayoutPanel.Conceal(false, CloseInline);
                    else TopBarPopupMotion.Hide(inline, false, CloseInline, slide: inline != QuickSettingsPanel && inline != ResultsPanel && inline != OverviewDesktopPanel);
                }
                continue;
            }

            if (ReferenceEquals(popup, MoveLayoutPanel)) MoveLayoutPanel.Reset();
            if (popup is FrameworkElement hidden)
            {
                if (_closingInlinePanels.Remove(hidden)) CollapseOverviewElement(hidden);
                else hidden.Visibility = Visibility.Collapsed;
                ForgetInlineHeight(hidden);
            }
            if (ReferenceEquals(popup, OverviewDesktopPanel)) SetSharedDesktopSurface(_taskViewBarVisible);
            _popupOrder.RemoveAt(i);
        }

        foreach (var popup in active)
        {
            if (!_popupOrder.Contains(popup))
            {
                _popupOrder.Add(popup);
            }
            else if (popup is not FrameworkElement panel || !_closingInlinePanels.Remove(panel))
            {
                continue;
            }

            if (popup is FrameworkElement inline)
            {
                _popupMeasurements.Remove(inline);
                if (inline == OverviewDesktopPanel) SetSharedDesktopSurface(true);
                inline.Visibility = Visibility.Visible;
                inline.IsHitTestVisible = true;
                if (inline == MoveLayoutPanel) MoveLayoutPanel.Reveal(_themes.ReduceMotion);
                else TopBarPopupMotion.Show(inline, _themes.ReduceMotion, slide: inline != QuickSettingsPanel && inline != ResultsPanel && inline != OverviewDesktopPanel);
            }
        }
        if (_overviewVisible && _popupOrder.Count > 0 && !ReferenceEquals(_popupOrder[0], OverviewDesktopPanel))
        {
            _popupOrder.Remove(OverviewDesktopPanel);
            _popupOrder.Insert(0, OverviewDesktopPanel);
        }

        if (_moveZonesVisible && _popupOrder.Remove(MoveLayoutPanel)) _popupOrder.Insert(0, MoveLayoutPanel);

        // Даже пока Wi-Fi или toast закрывается, «Центр управления» остаётся у своего
        // якоря. Сохраняем это место и на время его собственного закрытия.
        QuickSettingsPlacement? quickSettings = null;
        if (ViewModel.QuickSettings.IsOpen && _popupOrder.Remove(QuickSettingsPanel))
        {
            _popupOrder.Insert(0, QuickSettingsPanel);
            quickSettings = ResolveQuickSettingsPlacement();
        }

        var search = ResolveSearchPopupPlacement();
        var searchWidth = Math.Min(search.Width, Math.Max(0, Layout.ActualWidth - 2 * (Math.Max(OverviewLeftGroup.ActualWidth, OverviewRightGroup.ActualWidth) + 10)));
        if (SearchHit.Width != searchWidth) SearchHit.Width = searchWidth;
        if (SearchPill.Width != searchWidth) SearchPill.Width = searchWidth;
        SearchHit.Opacity = searchWidth < 100 ? 0 : 1;
        SearchHit.IsHitTestVisible = searchWidth >= 100;
        if (ViewModel.Calendar.IsOpen && _popupOrder.Remove(CalendarPanel)) _popupOrder.Insert(0, CalendarPanel);
        if (_networkPanel is { IsPresented: true, IsOpenOrOpening: true } shownNetwork && _popupOrder.Remove(shownNetwork))
            _popupOrder.Insert(0, shownNetwork);
        if (_bluetoothPanel is { IsPresented: true, IsOpenOrOpening: true } shownBluetooth && _popupOrder.Remove(shownBluetooth))
            _popupOrder.Insert(0, shownBluetooth);
        if (ViewModel.HasQuery && _popupOrder.Remove(ResultsPanel)) _popupOrder.Insert(0, ResultsPanel);

        double top = quickSettings?.Top ??
            (ReferenceEquals(_popupOrder.FirstOrDefault(), OverviewDesktopPanel) ? BarHeight - 4 : BarHeight + PopupGap);
        double inlineBottom = BarHeight;
        foreach (var popup in _popupOrder)
        {
            if (popup is FrameworkElement panel)
            {
                // The old popover can finish fading in place, without shifting the new anchor.
                if (_closingInlinePanels.Contains(panel))
                {
                    inlineBottom = Math.Max(inlineBottom, panel.Margin.Top + panel.ActualHeight);
                    continue;
                }
                if (panel == ResultsPanel)
                {
                    if (panel.Width != search.Width) panel.Width = search.Width;
                    var resultHeight = ApplyAnimatedInlineHeight(panel, search.Height,
                        Math.Max(1, (_monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height) / _scale - search.Top - 12));
                    if (panel.Margin.Top != search.Top) panel.Margin = new Thickness(0, search.Top, 0, 0);
                    inlineBottom = Math.Max(inlineBottom, search.Top + resultHeight);
                    continue;
                }

                var panelTop = panel == QuickSettingsPanel && quickSettings is { } fixedAnchor ? fixedAnchor.Top : top;
                var width = panel == OverviewDesktopPanel
                    ? Math.Clamp(_screenWidth / _scale - 24, 140, 980)
                    : panel == MoveLayoutPanel ? 330 : panel == CalendarPanel
                        ? Math.Min(CalendarWidth, Math.Max(240, _screenWidth / _scale - 16)) : QuickSettingsPlacement.PreferredWidth;
                if (panel == QuickSettingsPanel && quickSettings is { } anchored) width = anchored.Width;
                var margin = panel.Margin;
                var right = panel == QuickSettingsPanel && quickSettings is { } fixedRight
                    ? fixedRight.Right : panel == CalendarPanel ? 0 : margin.Right;
                if (panel == QuickSettingsPanel || panel == CalendarPanel)
                {
                    var proposed = ResolveAroundSearch(_screenWidth / _scale - right - width, panelTop, width,
                        Math.Max(56, panel.ActualHeight), search);
                    right = Math.Max(0, _screenWidth / _scale - width - proposed.X);
                    panelTop = proposed.Y;
                }
                if (margin.Top != panelTop || margin.Right != right)
                {
                    panel.Margin = new Thickness(margin.Left, panelTop, right, margin.Bottom);
                    _popupMeasurements.Remove(panel);
                }

                if (panel == QuickSettingsPanel && quickSettings is { } placement)
                {
                    if (panel.Width != width) panel.Width = width;
                    if (panel.MaxHeight != placement.MaxHeight)
                    {
                        panel.MaxHeight = placement.MaxHeight;
                        _popupMeasurements.Remove(panel);
                    }
                }
                if (panel == OverviewDesktopPanel && panel.MaxWidth != width) panel.MaxWidth = width;
                if (panel == CalendarPanel)
                {
                    var screenHeight = _monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height;
                    var maximum = Math.Max(180, screenHeight / _scale - panelTop - 12);
                    if (Math.Abs(panel.MaxHeight - maximum) > 0.5)
                    {
                        panel.MaxHeight = maximum;
                        _popupMeasurements.Remove(panel);
                    }
                    if (panel.Width != width) panel.Width = width;
                }
                if (panel is Border frame && (panel == QuickSettingsPanel || panel == OverviewDesktopPanel))
                {
                    var screenHeight = _monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height;
                    var maximum = Math.Max(1, screenHeight / _scale - panelTop - 12);
                    if (panel == QuickSettingsPanel) maximum = Math.Min(maximum, panel.MaxHeight);
                    var contentHeight = ApplyAnimatedInlineHeight(panel, MeasureInlineContent(frame, width), maximum);
                    inlineBottom = Math.Max(inlineBottom, panelTop + contentHeight);
                    top = Math.Max(top, panelTop + contentHeight + PopupGap);
                    continue;
                }

                if (!_popupMeasurements.TryGetValue(panel, out var measurement) || measurement.Width != width)
                {
                    var availableWidth = panel == QuickSettingsPanel ? width + right : width;
                    if (panel == CalendarPanel)
                    {
                        var inset = CalendarPanel.Padding.Left + CalendarPanel.Padding.Right +
                            CalendarPanel.BorderThickness.Left + CalendarPanel.BorderThickness.Right;
                        var verticalInset = CalendarPanel.Padding.Top + CalendarPanel.Padding.Bottom +
                            CalendarPanel.BorderThickness.Top + CalendarPanel.BorderThickness.Bottom;
                        var naturalHeight = PlannerPane.MeasurePopupContent(Math.Max(1, width - inset));
                        measurement = (width, Math.Min(CalendarPanel.MaxHeight, naturalHeight + verticalInset));
                    }
                    else
                    {
                        measurement = (width, Math.Max(0, MeasurePanelHeight(panel, availableWidth) - panelTop));
                    }
                    _popupMeasurements[panel] = measurement;
                }
                inlineBottom = Math.Max(inlineBottom, panelTop + measurement.ContentHeight);
                top = Math.Max(top, panelTop + measurement.ContentHeight + PopupGap);
                continue;
            }

            double Place(RectInt32 bounds, int anchorX, Action<int, int> shift)
            {
                var proposed = ResolveAroundSearch((anchorX - _screenLeft) / _scale, top,
                    bounds.Width / _scale, bounds.Height / _scale, search);
                var desiredX = _screenLeft + (int)Math.Round(proposed.X * _scale);
                var desiredY = _screenTop - _lastHidden + (int)Math.Round(proposed.Y * _scale);
                if (bounds.X != desiredX || bounds.Y != desiredY)
                    shift(desiredY - bounds.Y, desiredX - bounds.X);
                return proposed.Y + bounds.Height / _scale + PopupGap;
            }

            top = popup switch
            {
                NetworkPanelWindow window => Place(new RectInt32(window.AppWindow.Position.X, window.AppWindow.Position.Y,
                    window.AppWindow.Size.Width, window.AppWindow.Size.Height), window.PopupAnchorX, window.ShiftBy),
                BluetoothPanelWindow window => Place(new RectInt32(window.AppWindow.Position.X, window.AppWindow.Position.Y,
                    window.AppWindow.Size.Width, window.AppWindow.Size.Height), window.PopupAnchorX, window.ShiftBy),
                VolumeToastWindow window when window.PopupBounds is { } bounds => Place(bounds, window.PopupAnchorX, window.ShiftBy),
                QuickAccessWindow window => Place(UtilityBounds(window), window.PopupAnchorX, window.ShiftBy),
                ClockToolsWindow window => Place(UtilityBounds(window), window.PopupAnchorX, window.ShiftBy),
                AudioMixerWindow window => Place(UtilityBounds(window), window.PopupAnchorX, window.ShiftBy),
                LanguageToastWindow window when window.PopupBounds is { } bounds => Place(bounds, window.PopupAnchorX, window.ShiftBy),
                DeviceToastWindow window when window.PopupBounds is { } bounds => Place(bounds, window.PopupAnchorX, window.ShiftBy),
                _ => top,
            };
        }

        _nextPopupTopDips = top;
        return OverviewDesktopPanel.Visibility == Visibility.Visible ? inlineBottom + 2 : inlineBottom;
    }

    private SearchPopupPlacement ResolveSearchPopupPlacement()
    {
        var screenHeight = _monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height;
        return SearchPopupPlacement.Resolve(_screenWidth / _scale, screenHeight / _scale,
            BarHeight, PopupGap, ViewModel.Results.Count);
    }

    private QuickSettingsPlacement ResolveQuickSettingsPlacement()
    {
        var screenHeight = _monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height;
        var anchorRight = StatusPill.ActualWidth > 0
            ? StatusPill.TransformToVisual(Root).TransformPoint(new Point(StatusPill.ActualWidth, 0)).X
            : (double?)null;
        return QuickSettingsPlacement.Resolve(_screenWidth / _scale, screenHeight / _scale, BarHeight, anchorRight);
    }

    private (double X, double Y) ResolveAroundSearch(double x, double y, double width, double height,
        SearchPopupPlacement search)
    {
        if (ResultsPanel.Visibility != Visibility.Visible) return (x, y);
        var screenHeight = _monitorTarget.Target?.Bounds.Height ?? DisplayArea.Primary.OuterBounds.Height;
        return SearchPopupAvoidance.Resolve(x, y, width, height, search,
            _screenWidth / _scale, screenHeight / _scale, PopupGap);
    }

    /// <summary>Центр индикатора по X в физических пикселях экрана.</summary>
    private int GetIconCenterX(FrameworkElement icon)
    {
        var position = icon.TransformToVisual(null).TransformPoint(new Point(icon.ActualWidth / 2, 0));
        return _screenLeft + (int)Math.Round(position.X * _scale);
    }

    private void OnOpenWindowsSettings(object sender, RoutedEventArgs e) => ShellTargets.Open("ms-settings:");

    private void OnOpenSoundSettings(object sender, RoutedEventArgs e) => ShellTargets.Open("ms-settings:sound");

    private void OnOpenDisplaySettings(object sender, RoutedEventArgs e) => ShellTargets.Open("ms-settings:display");

    /// <summary>Клавиатура Glance: стрелки двигают выбор, Enter открывает, Escape очищает.</summary>
    private async void OnSearchKeyDown(object sender, KeyRoutedEventArgs e)
    {
        try
        {
            switch (e.Key)
            {
                case VirtualKey.Enter:
                    e.Handled = true;
                    await ViewModel.ActivateSelectedAsync();
                    break;

                case VirtualKey.Escape:
                    e.Handled = true;
                    ViewModel.ClearSearch();
                    break;

                case VirtualKey.Down:
                    e.Handled = true;
                    ViewModel.MoveSelection(1);
                    if (ViewModel.SelectedResult is { } next) ResultsList.ScrollIntoView(next);
                    break;

                case VirtualKey.Up:
                    e.Handled = true;
                    ViewModel.MoveSelection(-1);
                    if (ViewModel.SelectedResult is { } previous) ResultsList.ScrollIntoView(previous);
                    break;

                default:
                    break;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.TopBar: handling a search key failed. {exception}");
        }
    }

    private async void OnResultClicked(object sender, ItemClickEventArgs e)
    {
        try
        {
            if (e.ClickedItem is GlanceResultViewModel result)
                await ViewModel.ActivateSelectedAsync(result);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.TopBar: opening a search result failed. {exception}");
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TopBarViewModel.Devices))
        {
            var active = ViewModel.Devices.Select(device => device.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in _deviceToasts.Keys.Where(id => id.Length != 0 && !active.Contains(id)).ToArray())
            {
                var toast = _deviceToasts[id];
                _deviceToasts.Remove(id);
                toast.Close();
            }
            QueueOverlayBoundsUpdate();
        }

        if (e.PropertyName is nameof(TopBarViewModel.HasResults) or nameof(TopBarViewModel.HasQuery))
        {
            if (ViewModel.HasQuery)
            {
                HoldRevealed();
            }
            QueueOverlayBoundsUpdate();
        }
    }

    /// <summary>
    /// Размер окна и регион зависят от видимости «Центра управления».
    /// </summary>
    private void OnQuickSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(QuickSettingsViewModel.IsOpen))
        {
            if (ViewModel.QuickSettings.IsOpen)
            {
                HoldRevealed();
            }
            else
            {
                _ = DispatcherQueue.TryEnqueue(RestoreInput);
            }

            QueueOverlayBoundsUpdate();

            // Схема подписей панели считается по фону под ней, а он известен только
            // после раскладки: сначала окно получает новую высоту, потом читается фон.
            QueueGlassTextRefresh();
        }
    }

    /// <summary>
    /// Громкость изменилась вне панели (клавиши мультимедиа, системный микшер, колесо
    /// мыши): показывается всплывающий индикатор под верхней панелью — так же, как
    /// Windows показывает свой.
    /// </summary>
    private void OnVolumeChangedExternally(object? sender, EventArgs e)
    {
        if (_closed)
        {
            return;
        }

        if (!DispatcherQueue.HasThreadAccess)
        {
            _ = DispatcherQueue.TryEnqueue(() => OnVolumeChangedExternally(sender, e));
            return;
        }

        ShowVolumeToast();
    }

    /// <summary>
    /// Размер окна и регион зависят от видимости календаря.
    /// </summary>
    /// <summary>
    /// Раскрытая панель окна: по её области читается фон под подписями. Порядок совпадает
    /// с порядком наложения: результаты поиска, «Центр управления», календарь.
    /// </summary>
    private Border? OpenPanel()
    {
        if (ViewModel.QuickSettings.IsOpen)
        {
            return QuickSettingsPanel;
        }

        if (ViewModel.Calendar.IsOpen)
        {
            return CalendarPanel;
        }

        return ViewModel.HasQuery ? ResultsPanel : null;
    }

    /// <summary>
    /// Пересчитывает схему подписей под изменившийся фон. Вызывается при открытии панели
    /// и при смене активного окна: под панелью оказывается другой рабочий стол, окно
    /// приложения или страница, и цвет подписей должен следовать за ним.
    /// </summary>
    private void ApplyPanelTheme()
    {
        var panel = OpenPanel();
        _themes.ApplyFromSettings(Root, panel, popupGlassAvailable: _backdrop?.HasGlass == true,
            barUnderlay: _barUnderlay, barLightTone: _barLightTone);
        if (ReferenceEquals(panel, CalendarPanel))
            ThemeApplicator.ApplyPopoverChildPalette(CalendarPanel, PlannerPane);
    }

    private void QueueGlassTextRefresh()
    {
        if (_closed || _glassRefreshPending) return;
        _glassRefreshPending = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _glassRefreshPending = false;
            if (!_closed) ApplyPanelTheme();
        });
    }

    private void OnCalendarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CalendarViewModel.IsOpen))
        {
            PlannerPane.SetOpen(ViewModel.Calendar.IsOpen);
            if (ViewModel.Calendar.IsOpen)
            {
                HoldRevealed();
            }
            else
            {
                _ = DispatcherQueue.TryEnqueue(RestoreInput);
            }

            QueueOverlayBoundsUpdate();
            QueueGlassTextRefresh();
        }
    }

    /// <summary>
    /// Команда поиска <c>open-shell</c> просит показать главное окно: панель им не владеет,
    /// поэтому переключение выполняет владелец.
    /// </summary>
    private void OnActivateRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_owner is MainWindow mainWindow)
            {
                mainWindow.ShowFromTray();
            }
            else
            {
                _owner.Activate();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.TopBar: activating the main window failed. {exception}");
        }
    }

    /// <summary>
    /// Команда поиска <c>open-explorer</c> просит открыть проводник Glaze Shell: панель
    /// окном не владеет, поэтому запрос пересылается приложению.
    /// </summary>
    private void OnExplorerRequested(object? sender, string? path) => ExplorerRequested?.Invoke(this, path);

    /// <summary>Левая кнопка «лупа»: открывает поиск Glance.</summary>
    private void OnGlanceClick(object sender, RoutedEventArgs e) => FocusSearch();

    /// <summary>Левая кнопка «папка»: открывает проводник Glaze Shell.</summary>
    private void OnLauncherExplorerClick(object sender, RoutedEventArgs e) =>
        ExplorerRequested?.Invoke(this, null);

    /// <summary>Левая кнопка «рабочий стол»: сворачивает все окна штатной командой оболочки.</summary>
    private void OnShowDesktopClick(object sender, RoutedEventArgs e) => DesktopActions.ShowDesktop();

    private void OnTaskViewClick(object sender, RoutedEventArgs e)
    {
        if (Application.Current is not App app || !app.TryToggleTaskView())
            DesktopActions.ShowTaskView();
    }

    /// <summary>
    /// Кнопка «Закрыть Glaze Shell» в «Центре управления»: главное окно уходит в трей,
    /// панели и применённое оформление остаются. Выход — через значок в трее.
    /// </summary>
    private void OnHideToTrayClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CloseQuickSettings();
        HideRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnOpenMainWindowClick(object sender, RoutedEventArgs e)
    {
        ViewModel.CloseQuickSettings();
        OnActivateRequested(this, EventArgs.Empty);
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        CancelSearchFocus();
        OverlayWindow.SetNonActivating(_hwnd, true);

        if (OverlayWindow.TryGetForegroundWindow(out var active, out _) &&
            (UtilityPanelHasFocus(active) || active == (_networkPanel is { IsPresented: true } network ? WinRT.Interop.WindowNative.GetWindowHandle(network) : 0) ||
             active == (_bluetoothPanel is { IsPresented: true } bluetooth ? WinRT.Interop.WindowNative.GetWindowHandle(bluetooth) : 0)))
        {
            return;
        }

        _inputEnabled = false;
        _previousForegroundHwnd = 0;
        // Клик по рабочему столу или другому приложению — это «light dismiss»: поиск,
        // «Центр управления» и календарь закрываются вместе со своими панелями.
        ViewModel.CloseQuickSettings();
        ViewModel.CloseCalendar();
        ViewModel.ClearSearch();

        _collapseAt = DateTimeOffset.UtcNow + CollapseDelay;
    }

    /// <summary>
    /// Переприменяет тему и обновляет фон окна. В режиме высокой контрастности стекло
    /// отключается: полупрозрачные pill поверх рабочего стола нечитаемы, а непрозрачный фон
    /// берётся из системной палитры.
    /// </summary>
    private void OnSettingsChanged(SettingsChanged changed)
    {
        if (_closed)
        {
            return;
        }

        if (!DispatcherQueue.HasThreadAccess)
        {
            _ = DispatcherQueue.TryEnqueue(() => OnSettingsChanged(changed));
            return;
        }

        var prior = _lastTopBarSettings;
        _lastTopBarSettings = changed.Settings;
        var impact = Core.Settings.SettingsImpacts.Between(prior, changed.Settings);
        if ((impact & (Core.Settings.SettingsImpact.TopBarMaterial | Core.Settings.SettingsImpact.Motion)) != 0)
        {
            ApplyPanelTheme();
            ApplyBackdrop();
            _networkPanel?.RefreshBackdrop();
            _bluetoothPanel?.RefreshBackdrop();
            RefreshUtilityPanels();
        }
        _hideInOwnProcess = changed.Settings.HidePanelsInGlazeShell;
        _topBarHidesWithQuickSettings = changed.Settings.TopBarHidesWithQuickSettings;
        ViewModel.ShowVolumeCount = changed.Settings.TopBarVolumePercent;
        ViewModel.ShowAppIcons = changed.Settings.GlanceAppIcons;
        ViewModel.DeviceRowLimit = changed.Settings.TopBarDeviceRowLimit;
        if (prior.TopBarVolumePercent != changed.Settings.TopBarVolumePercent ||
            prior.TopBarDeviceRowLimit != changed.Settings.TopBarDeviceRowLimit ||
            prior.TopBarHidesWithQuickSettings != changed.Settings.TopBarHidesWithQuickSettings ||
            impact.HasFlag(Core.Settings.SettingsImpact.TopBarMaterial))
            QueueOverlayBoundsUpdate();
    }

    /// <summary>
    /// Реакция на изменение конфигурации мониторов: верхняя панель переезжает на целевой
    /// монитор вместе с остальной оболочкой, без перезапуска (функция I6).
    /// </summary>
    private void OnDisplayChanged(DisplayChanged changed)
    {
        _monitorTarget.Update(changed.Monitors);

        _ = DispatcherQueue.TryEnqueue(UpdateOverlayBounds);
    }

    /// <summary>
    /// Стеклянный фон окна: Acrylic по региональной маске, поэтому размытие видно только
    /// внутри полосы и раскрытых панелей, а не по всему прямоугольнику окна. Плотность
    /// тонирования берётся из ползунка прозрачности верхней панели.
    /// </summary>
    private bool ApplyBackdrop()
    {
        if (_closed) return false;
        var key = _themes.GetTopBarMaterialKey();
        if (_backdropKey == key) return false;
        _backdropKey = key;

        var prior = _backdrop;
        _backdrop = _themes.ReconcilePanelBackdrop(this, PanelSurface.TopBar, materialChanged: QueueGlassTextRefresh, bindClientBrushFirst: true);
        if (!ReferenceEquals(prior, _backdrop)) QueueGlassTextRefresh();
        return true;
    }
}
