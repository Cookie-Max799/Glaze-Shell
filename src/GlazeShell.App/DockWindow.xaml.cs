using System.Collections.Specialized;
using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;

namespace GlazeShell.App;

/// <summary>
/// Плавающий dock (A1, базовый слайс): topmost-окно без записи в панели задач, со стеклянным
/// фоном и скруглёнными углами. Показывается без перехвата фокуса, поэтому нажатия не
/// забирают фокус у активного приложения.
/// </summary>
public sealed partial class DockWindow : Window
{
    private const double TileSize = DockItemViewModel.BaseTileDips;
    private const int Gap = 4;
    private const int SeparatorWidth = 2;
    private const int PaddingHorizontal = 20;
    private const int PaddingTop = 25;
    private const int PaddingBottom = 9;
    private const double ScrollInset = 8;

    /// <summary>Радиус капсулы dock (DESIGN §7.5: радиус 22).</summary>
    private const int PillRadius = 22;

    /// <summary>
    /// Максимальный подъём и масштаб плитки под курсором (DESIGN §7.5: 8 DIP / 1.2).
    /// Верхний отступ оставляет место для увеличения и подъёма плитки.
    /// </summary>
    private const double HoverLift = 8;
    private const double HoverScale = 1.2;

    /// <summary>
    /// Радиус зоны магнификации: влияние курсора на плитку спадает как гауссова кривая
    /// <c>exp(-(d/σ)²)</c>. При σ ≈ 1.2·плитки сосед получает около 1.08 / 6 px, как в
    /// DESIGN §7.5, а вторая плитка — уже почти ноль. Это даёт непрерывный «горб» вокруг
    /// курсора, как в dock macOS, вместо увеличения строго одной плитки с соседями.
    /// </summary>
    private const double MagnifySigma = TileSize * 1.45;

    private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(220);

    /// <summary>Сколько dock остаётся раскрытым после нажатия клавиши Windows.</summary>
    private static readonly TimeSpan RevealHold = TimeSpan.FromMilliseconds(1500);

    /// <summary>
    /// Сколько панель ещё держится после того, как курсор вышел из её контура. Короткая пауза
    /// нужна только чтобы док не мигал, когда курсор проскакивает кромку насквозь; раньше
    /// здесь было трёхсекундное ожидание, и панель висела открытой без причины.
    /// </summary>
    private static readonly TimeSpan CursorExitDelay = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Длительность выезда и ухода. Обе короткие и предсказуемые: экспоненциальное
    /// «догоняние» цели растягивало выезд на полсекунды и заканчивалось микрошагами,
    /// которые читались как дрожание.
    /// </summary>
    private static readonly TimeSpan RevealOpenDuration = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan RevealCloseDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Высота «горячей зоны» у нижней кромки экрана: в чужом приложении dock полностью
    /// скрыт и вызывается касанием кромки или клавишей Windows.
    /// </summary>
    private const int BottomHotZone = 2;

    /// <summary>Порог, ниже которого пересчёт визуала пропускается (меньше пиксельного шума).</summary>
    private const double MagnifyScaleEpsilon = 0.002;
    private const double MagnifyLiftEpsilon = 0.05;

    private readonly Window _owner;
    private readonly ThemeApplicator _themes;
    private readonly IDisposable _settingsChanged;
    private readonly IDisposable _displayChanged;
    private readonly ShellMonitorTarget _monitorTarget;

    // Магнификация не может опираться только на PointerMoved: окно показано без активации
    // (WS_EX_NOACTIVATE), и WinUI не всегда доставляет ему события ввода. Поэтому позиция
    // курсора читается глобально таймером и переводится в координаты ленты плиток.
    private static readonly TimeSpan IdleCursorInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ActiveCursorInterval = TimeSpan.FromMilliseconds(33);
    private readonly DispatcherTimer _cursorWatch = new() { Interval = IdleCursorInterval };
    private int? _lastCursorX;
    private double _deviceScale = 1;

    private nint _hwnd;
    private double _windowLeft;
    private double _windowTop;
    private bool _cursorInside;
    private bool _closed;
    private bool _cursorWatchRunning;
    private PanelBackdrop? _backdrop;
    private MenuFlyout? _contextFlyout;

    private readonly int _ownProcessId = Environment.ProcessId;

    /// <summary>Активное окно и признак «чужая программа» — от него зависит видимость док-панели.</summary>
    private nint _foregroundHwnd;
    private bool _foreignForeground;
    private bool _desktopForeground;

    /// <summary>Активно окно Glaze Shell: при включённой настройке dock убирается.</summary>
    private bool _ownForeground;

    /// <summary>Скрывать ли dock, пока активно окно Glaze Shell (настройка этапа 4).</summary>
    private bool _hideInOwnProcess;

    /// <summary>Активно окно оболочки Windows (рабочий стол, «Пуск», поиск, уведомления).</summary>
    private bool _shellForeground;

    /// <summary>Клавиша Windows была нажата в прошлом кадре: нужен фронт нажатия.</summary>

    /// <summary>До какого момента dock остаётся раскрытым по клавише Windows.</summary>
    private DateTimeOffset _revealUntil = DateTimeOffset.MinValue;

    /// <summary>До какого момента панель ещё держится после ухода курсора из контура.</summary>
    private DateTimeOffset _cursorExitUntil = DateTimeOffset.MinValue;

    /// <summary>Прогресс выезда: 1 — панель у нижнего края, 0 — полностью за ним.</summary>
    private double _reveal = 1.0;

    /// <summary>Куда движется панель: цель берётся из состояния, а шаг считает анимация.</summary>
    private double _revealTarget = 1.0;

    /// <summary>Откуда начался текущий выезд/уход и когда он стартовал.</summary>
    private double _revealFrom = 1.0;
    private long _revealStepStart;

    /// <summary>
    /// Цикл отрисовки движения панели. Он работает только пока
    /// выезд или уход не завершён, поэтому в покое dock не будит поток интерфейса лишний раз.
    /// </summary>
    private readonly UiFrameLoop _revealWatch;

    private int _dockLeft;
    private int _dockTop;
    private int _dockWidth;
    private bool _itemsUpdateQueued;
    internal event Action? BoundsChanged;
    private int _dockSizePercent;
    private int _dockMaxWidthPercent;
    private double _layoutScale = 1;
    private int _dockHeight;
    private RectInt32 _appliedPlacement;

    /// <summary>Состав плиток на прошлом проходе: по нему видно, какие плитки появились.</summary>
    private bool _tileEntrancePending;
    private readonly HashSet<string> _knownKeys = new(StringComparer.Ordinal);

    /// <summary>Плитка, у которой проигрывается анимация появления, чтобы не запускать её дважды.</summary>
    private readonly HashSet<string> _enteringKeys = new(StringComparer.Ordinal);

    // Кэш раскладки плиток в координатах ItemsControl: пересчитывается после изменения состава
    // и при изменении размеров, чтобы на каждое движение курсора не обходить визуальное дерево.
    private double[] _tileCenters = [];
    private double[] _tileHalfWidths = [];
    private double[] _lastScale = [];
    private double[] _lastLift = [];
    private double[] _lastOffset = [];
    private double[] _spreadOffsets = [];
    private double[] _slotLefts = [];
    private double[] _slotWidths = [];
    private double[] _targetScales = [];
    private double[] _targetLifts = [];
    private bool _centersDirty = true;
    private int _glowIndex = -1;

    public DockWindow(
        ISettingsManager settings,
        IApplicationManager applications,
        IApplicationLauncher launcher,
        IWindowManager windows,
        IEventManager events,
        IMonitorManager monitors,
        ThemeApplicator themes,
        Window owner)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(monitors);

        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _monitorTarget = new ShellMonitorTarget(monitors);
        var initialSettings = settings.GetSettings();
        _hideInOwnProcess = initialSettings.HidePanelsInGlazeShell;
        _dockSizePercent = initialSettings.DockSizePercent;
        _dockMaxWidthPercent = initialSettings.DockMaxWidthPercent;

        ViewModel = new DockViewModel(applications, launcher, windows, settings, events, DispatcherQueue);

        InitializeComponent();
        _revealWatch = new UiFrameLoop(DispatcherQueue, RenderReveal);
        DockScroll.ViewChanged += (_, _) => _lastCursorX = null;
        AppWindow.IsShownInSwitchers = false;
        Title = "Glaze Shell — Dock";

        // Панель показывается без активации, поэтому Activated не приходит и x:Bind
        // не обновлялись бы: плитки приложений оставались бы пустыми.
        Bindings?.Update();

        _themes.ApplyFromSettings(Root, Root, PanelSurface.Dock);

        ViewModel.StartRequested += OnStartRequested;
        ViewModel.Items.CollectionChanged += OnItemsChanged;
        Tiles.SizeChanged += OnTilesSizeChanged;
        Tiles.LayoutUpdated += OnTilesLayoutUpdated;
        DockScroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnDockWheel), true);
        _settingsChanged = events.Subscribe<SettingsChanged>(OnSettingsChanged);
        _displayChanged = events.Subscribe<DisplayChanged>(OnDisplayChanged);

        _cursorWatch.Tick += OnCursorWatchTick;

        Activated += OnActivated;

        ConfigureOverlay();

        Closed += (_, _) =>
        {
            _closed = true;
            _cursorWatch.Stop();
            _cursorWatch.Tick -= OnCursorWatchTick;
            _revealWatch.Stop();
            Activated -= OnActivated;
            ViewModel.StartRequested -= OnStartRequested;
            ViewModel.Items.CollectionChanged -= OnItemsChanged;
            Tiles.SizeChanged -= OnTilesSizeChanged;
            Tiles.LayoutUpdated -= OnTilesLayoutUpdated;
            _settingsChanged.Dispose();
            _displayChanged.Dispose();
            _backdrop?.Dispose();
            ViewModel.Dispose();
        };
    }

    public DockViewModel ViewModel { get; }

    /// <summary>
    /// Показывает dock на время после нажатия клавиши Windows или жеста тачпада:
    /// панель выезжает из-за нижнего края, даже если активно чужое приложение.
    /// </summary>
    public void Reveal()
    {
        if (_closed)
        {
            return;
        }

        _windowSwitch.Allow();
        _suppressed = false;
        _revealUntil = DateTimeOffset.UtcNow + RevealHold;
        UpdateReveal();
    }

    public bool IsRevealed => !_suppressed &&
        (_reveal > 0.5 || DateTimeOffset.UtcNow < _revealUntil);

    private bool _suppressed;

    /// <summary>
    /// Панель держится раскрытой независимо от активного окна. Нужно меню «Пуск» на
    /// рабочем столе: оно не перекрывает нижнюю панель, и та остаётся частью оболочки,
    /// хотя фокус формально ушёл в собственное окно.
    /// </summary>
    private bool _pinned;
    private bool _overviewVisible;
    private bool _movingWindow;

    internal void SetWindowMove(bool moving)
    {
        _movingWindow = moving;
        if (moving)
        {
            _windowSwitch.Allow();
            OverlayWindow.RaiseTopMost(_hwnd);
        }
        UpdateReveal();
    }
    private readonly PanelSwitchState _windowSwitch = new();

    internal RectInt32? OverviewBounds => _dockWidth > 0 && _dockHeight > 0
        ? new RectInt32(_dockLeft, _dockTop, _dockWidth, _dockHeight)
        : null;

    internal void BeginPanelSwitch()
    {
        _windowSwitch.Begin();
        StopRevealWatch();
    }

    internal void EndPanelSwitch(bool dismiss)
    {
        _windowSwitch.End(dismiss);
        if (dismiss)
        {
            _revealUntil = DateTimeOffset.MinValue;
            _cursorExitUntil = DateTimeOffset.MinValue;
        }
        UpdateReveal();
    }

    public void SetOverviewVisible(bool visible)
    {
        _overviewVisible = visible;
        if (visible) _windowSwitch.Allow();
        UpdateReveal();
        if (visible)
        {
            OverlayWindow.RaiseTopMost(_hwnd);
        }
    }

    internal void KeepAboveOverview(nint overview) => OverlayWindow.KeepAbove(_hwnd, overview);

    public void SetSuppressed(bool suppressed)
    {
        _suppressed = suppressed;
        if (suppressed)
        {
            _revealUntil = DateTimeOffset.MinValue;
            _cursorExitUntil = DateTimeOffset.MinValue;
        }
        UpdateReveal();
    }

    /// <summary>
    /// Удерживает панель раскрытой, пока поверх рабочего стола открыто меню «Пуск».
    /// Настройка «скрывать панели в Glaze Shell» относится к большим окнам оболочки:
    /// меню их не перекрывает, поэтому нижняя панель остаётся видимой.
    /// </summary>
    public void SetPinned(bool pinned)
    {
        if (_pinned == pinned)
        {
            return;
        }

        _pinned = pinned;
        if (pinned) _windowSwitch.Allow();
        UpdateReveal();
    }

    /// <summary>Просьба открыть меню «Пуск»: приходит от левой плитки dock.</summary>
    public event EventHandler? StartRequested;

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

        ApplyBackdrop();

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd);
        OverlayWindow.SetNonActivating(_hwnd, true);

        UpdateDockSize();
        OverlayWindow.ShowWithoutActivation(_hwnd);

        _ = ViewModel.InitializeAsync();
    }

    /// <summary>
    /// Ставит dock по центру целевого монитора вплотную к нижнему краю экрана: панель не
    /// парит над краем, а растворяется в нём — нижние углы прямые, скруглены только верхние
    /// (см. <see cref="OverlayWindow.ApplyTopRoundedRegion"/>). Рабочая область не
    /// резервируется, поэтому dock не смещает окна. Ширина считается по составу плиток:
    /// окно не должно быть шире содержимого, иначе стекло вышло бы за «pill».
    /// </summary>
    /// <remarks>
    /// Положение считается по целевому монитору (функция I6): при переносе dock на другой
    /// монитор учитываются его собственные границы и масштаб, поэтому панель одинаково
    /// выглядит при смешанном масштабировании.
    /// </remarks>


    private void OnDockWheel(object sender, PointerRoutedEventArgs args)
    {
        var wheel = args.GetCurrentPoint(DockScroll).Properties;
        if (DockScroll.ScrollableWidth <= 0 || wheel.IsHorizontalMouseWheel)
        {
            return;
        }

        var offset = Math.Clamp(DockScroll.HorizontalOffset - wheel.MouseWheelDelta, 0, DockScroll.ScrollableWidth);
        args.Handled = DockScroll.ChangeView(offset, null, null, disableAnimation: true);
    }

    private void UpdateDockSize()
    {
        if (_closed)
        {
            return;
        }
        if (_hwnd == 0)
        {
            return;
        }

        var target = _monitorTarget.Target;
        var scale = target?.ScaleFactor ?? OverlayWindow.GetScaleFactor(_hwnd);

        _deviceScale = scale > 0 ? scale : 1;
        _lastCursorX = null;
        var screen = DisplayArea.Primary.OuterBounds;
        var screenWidth = target?.Bounds.Width ?? screen.Width;
        var screenHeight = target?.Bounds.Height ?? screen.Height;
        var screenScale = Math.Clamp(screenHeight / scale / 900, 0.85, 1.2);
        _layoutScale = screenScale * _dockSizePercent / 100;
        var padding = new Thickness(
            PaddingHorizontal * _layoutScale, PaddingTop * _layoutScale,
            PaddingHorizontal * _layoutScale, PaddingBottom * _layoutScale);
        var scrollInset = ScrollInset * _layoutScale;
        DockScroll.Margin = new Thickness(scrollInset, 0, scrollInset, 0);
        Tiles.Padding = padding;
        ViewModel.SetLayoutScale(_layoutScale, scale);

        var tiles = 0;
        var separators = 0;

        foreach (var item in ViewModel.Items)
        {
            if (item.IsSeparator)
            {
                separators++;
            }
            else
            {
                tiles++;
            }
        }

        var count = ViewModel.Items.Count;
        var content = (tiles * TileSize * _layoutScale) + (separators * SeparatorWidth) + ((count > 1 ? count - 1 : 0) * Gap);
        var widthLimit = screenWidth / scale * _dockMaxWidthPercent / 100;
        var widthDip = Math.Min(widthLimit, content + padding.Left + padding.Right + 2 * scrollInset);
        var heightDip = TileSize * _layoutScale + padding.Top + padding.Bottom;

        var width = (int)Math.Round(widthDip * scale);
        var height = (int)Math.Round(heightDip * scale);

        int left;
        int top;

        if (target is not null)
        {
            var placement = ShellPlacementResolver.Resolve(target, ShellAnchor.Bottom, ShellAlignment.Center, widthDip, heightDip);
            left = placement.X;
            top = placement.Y;
        }
        else
        {
            // Мониторы неизвестны: dock остаётся на основном экране, как и раньше.
            var bounds = DisplayArea.Primary.OuterBounds;
            left = bounds.X + ((bounds.Width - width) / 2);
            top = bounds.Y + bounds.Height - height;
        }

        var previous = OverviewBounds;
        _dockLeft = left;
        _dockTop = top;
        _dockWidth = width;
        _dockHeight = height;

        ApplyDockFrame();
        if (previous != OverviewBounds) BoundsChanged?.Invoke();

        if (!_cursorWatchRunning)
        {
            _cursorWatchRunning = true;
            _cursorWatch.Start();
        }

    }

    private void ApplyDockFrame()
    {
        ApplyDockPlacement();
        _windowLeft = _appliedPlacement.X;
        _windowTop = _appliedPlacement.Y;

        // Капсула: окно обрезается прямоугольником со скруглённым верхом, поэтому
        // acrylic-backdrop заполняет только саму панель, а не прямоугольник вокруг неё.
        // Нижний край остаётся прямым — панель прижата к краю экрана.
        OverlayWindow.ApplyTopRoundedRegion(
            _hwnd,
            new PixelRect(0, 0, _dockWidth, _dockHeight),
            (int)Math.Round(PillRadius * _deviceScale * _layoutScale));
    }

    /// <summary>
    /// Применяет прогресс выезда: при <see cref="_reveal"/> = 1 панель стоит вплотную
    /// к нижнему краю, при 0 — целиком уходит за него. Положение сравнивается с прошлым,
    /// поэтому таймер курсора не дёргает окно на каждом кадре.
    /// </summary>
    private void ApplyDockPlacement()
    {
        if (_hwnd == 0 || _dockWidth <= 0 || _dockHeight <= 0)
        {
            return;
        }

        var offset = (int)Math.Round(_dockHeight * (1.0 - _reveal));
        var placement = new RectInt32(_dockLeft, _dockTop + offset, _dockWidth, _dockHeight);

        if (placement == _appliedPlacement)
        {
            return;
        }

        if (placement.Width == _appliedPlacement.Width && placement.Height == _appliedPlacement.Height)
            AppWindow.Move(new PointInt32(placement.X, placement.Y));
        else
            AppWindow.MoveAndResize(placement);
        _appliedPlacement = placement;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_itemsUpdateQueued) return;
        _itemsUpdateQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _itemsUpdateQueued = false;
            if (_closed) return;
            _centersDirty = true;
            _glowIndex = -1;
            UpdateDockSize();
            AnimateNewTiles();
        });
    }

    internal RectInt32? GetPinnedTileBounds(string applicationId)
    {
        var index = ViewModel.Items.ToList().FindIndex(item => item.IsPinned &&
            string.Equals(item.ApplicationId, applicationId, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || Tiles.ContainerFromIndex(index) is not FrameworkElement container ||
            container.ActualWidth <= 0 || !OverlayWindow.TryGetWindowBounds(_hwnd, out var dock)) return null;

        var center = container.TransformToVisual(Root)
            .TransformPoint(new Point(container.ActualWidth / 2, container.ActualHeight / 2));
        return new RectInt32(dock.X + (int)(center.X * _deviceScale),
            dock.Y + (int)(center.Y * _deviceScale), 1, 1);
    }

    private void OnTilesLayoutUpdated(object? sender, object args)
    {
        if (_tileEntrancePending) AnimateNewTiles();
    }

    /// <summary>
    /// Поднимает новую плитку снизу после раскладки её контейнера.
    /// </summary>
    private void AnimateNewTiles()
    {
        if (_closed)
        {
            return;
        }
        _tileEntrancePending = false;
        var present = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            var item = ViewModel.Items[index];

            if (item.IsSeparator)
            {
                continue;
            }

            if (_knownKeys.Contains(item.Key) || _enteringKeys.Contains(item.Key))
            {
                present.Add(item.Key);
                continue;
            }

            if (TileAt(index) is { ActualWidth: > 0 } tile && ReferenceEquals(tile.DataContext, item))
            {
                present.Add(item.Key);
                _enteringKeys.Add(item.Key);
                PlayEntrance(tile, item.Key);
            }
            else
            {
                _tileEntrancePending = true;
            }
        }

        _knownKeys.Clear();
        _knownKeys.UnionWith(present);
    }

    /// <summary>
    /// Анимация появления плитки: масштаб от 0.4 до 1 и подъём снизу. По завершении плитка
    /// возвращается к обычному состоянию, чтобы магнификация работала с чистого листа.
    /// </summary>
    private void PlayEntrance(Border tile, string key)
    {
        var (scaleTransform, translateTransform) = EnsureTransforms(tile);

        // Доступность (I5): при «уменьшить движение» плитка просто появляется.
        if (_themes.ReduceMotion)
        {
            scaleTransform.ScaleX = 1;
            scaleTransform.ScaleY = 1;
            translateTransform.X = 0;
            translateTransform.Y = 0;
            _enteringKeys.Remove(key);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(260);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var storyboard = new Storyboard();

        foreach (var property in new[] { nameof(ScaleTransform.ScaleX), nameof(ScaleTransform.ScaleY) })
        {
            var animation = new DoubleAnimation
            {
                From = 0.4,
                To = 1,
                Duration = duration,
                EasingFunction = easing,
            };

            Storyboard.SetTarget(animation, scaleTransform);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }

        var lift = new DoubleAnimation
        {
            From = tile.ActualHeight,
            EnableDependentAnimation = true,
            To = 0,
            Duration = duration,
            EasingFunction = easing,
        };

        Storyboard.SetTarget(lift, translateTransform);
        Storyboard.SetTargetProperty(lift, nameof(TranslateTransform.Y));
        storyboard.Children.Add(lift);

        storyboard.Completed += (_, _) =>
        {
            scaleTransform.ScaleX = 1;
            scaleTransform.ScaleY = 1;
            translateTransform.X = 0;
            translateTransform.Y = 0;
            _enteringKeys.Remove(key);
            _centersDirty = true;
        };

        storyboard.Begin();
    }

    internal bool IsPointerOverStartTile()
    {
        if (_hwnd == 0 || !AppWindow.IsVisible || TileAt(0) is not { DataContext: DockItemViewModel { IsStart: true } } tile ||
            !OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y))
        {
            return false;
        }

        var cursor = new Point(x / _deviceScale, y / _deviceScale);
        var bounds = tile.TransformToVisual(Root).TransformBounds(new Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
        return cursor.X >= 0 && cursor.Y >= 0 && cursor.X < Root.ActualWidth && cursor.Y < Root.ActualHeight &&
            bounds.Contains(cursor);
    }

    private void OnStartRequested(object? sender, EventArgs e) =>
        StartRequested?.Invoke(this, EventArgs.Empty);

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
            Trace.WriteLine($"GlazeShell.Dock: activating the main window failed. {exception}");
        }
    }

    /// <summary>
    /// Реакция на изменение настроек: переприменяет тему и обновляет фон окна. Если включено
    /// «уменьшить движение», текущая магнификация сразу сбрасывается, чтобы dock мгновенно
    /// принял спокойный вид.
    /// </summary>
    private void OnSettingsChanged(SettingsChanged changed) => _ = DispatcherQueue.TryEnqueue(() =>
    {
        if (_closed)
        {
            return;
        }

        _themes.ApplyFromSettings(Root, Root, PanelSurface.Dock);
        ApplyBackdrop();
        _hideInOwnProcess = changed.Settings.HidePanelsInGlazeShell;
        if (_dockSizePercent != changed.Settings.DockSizePercent ||
            _dockMaxWidthPercent != changed.Settings.DockMaxWidthPercent)
        {
            _dockSizePercent = changed.Settings.DockSizePercent;
            _dockMaxWidthPercent = changed.Settings.DockMaxWidthPercent;
            UpdateDockSize();
        }

        if (_themes.ReduceMotion)
        {
            ResetTiles();
        }
    });

    /// <summary>
    /// Реакция на изменение конфигурации мониторов: dock перекладывается на целевой монитор
    /// без перезапуска оболочки (функция I6).
    /// </summary>
    private void OnDisplayChanged(DisplayChanged changed)
    {
        _monitorTarget.Update(changed.Monitors);

        _ = DispatcherQueue.TryEnqueue(() => UpdateDockSize());
    }

    /// <summary>
    /// Включает или отключает стеклянный фон окна. В режиме высокой контрастности и при
    /// выключенной прозрачности backdrop убирается: полупрозрачный фон поверх произвольного
    /// рабочего стола нечитаем, а непрозрачный цвет берётся из темы.
    /// </summary>
    private void ApplyBackdrop()
    {
        if (_closed)
        {
            return;
        }

        var previous = _backdrop;
        SystemBackdrop = null;
        previous?.Dispose();
        _backdrop = _themes.CreatePanelBackdrop(PanelSurface.Dock) as PanelBackdrop;
        SystemBackdrop = _backdrop;
    }


    /// <summary>
    /// Следит за активным окном: на рабочем столе dock виден всегда, в чужом приложении
    /// скрывается. Собственный процесс не меняет режим, чтобы открытие настроек не прятало
    /// dock. При включённой настройке этапа 4 активное окно Glaze Shell тоже убирает панель.
    /// </summary>
    private void UpdateForegroundState()
    {
        if (!OverlayWindow.TryGetForegroundWindow(out var hwnd, out var processId))
        {
            if (_desktopForeground || Application.Current is App { IsStartMenuOpen: true })
            {
                return;
            }

            _foregroundHwnd = 0;
            // Нет активного окна (свайп, Task View): dock убирается, иначе висит над списком.
            ApplyForegroundState(own: false, foreign: true);
            return;
        }

        if (hwnd == _foregroundHwnd)
        {
            return;
        }

        _foregroundHwnd = hwnd;
        if (Application.Current is App app && (app.IsStartMenuWindow(hwnd) ||
            (_desktopForeground && processId == _ownProcessId && app.IsPanelWindow(hwnd)) ||
            (processId != _ownProcessId && app.IsReplacedSystemMenu(processId))))
        {
            return;
        }

        _desktopForeground = (Application.Current as App)?.IsDesktopWindow(hwnd, processId) == true;
        var own = !_desktopForeground && processId == _ownProcessId;
        var foreign = !_desktopForeground && !own && !ShellForeground.IsDesktopOrShellUi(hwnd, processId);

        ApplyForegroundState(own, foreign);
    }

    /// <summary>
    /// Применяет классификацию активного окна и сбрасывает временный показ dock.
    /// </summary>
    private void ApplyForegroundState(bool own, bool foreign)
    {
        if (own == _ownForeground && foreign == _foreignForeground)
        {
            return;
        }

        _ownForeground = own;
        _foreignForeground = foreign;
        _shellForeground = !own && !foreign;

        if (foreign)
        {
            _revealUntil = DateTimeOffset.MinValue;
            _cursorExitUntil = DateTimeOffset.MinValue;
        }
    }

    /// <summary>
    /// Видимость панели. При перекрытии dock уезжает за нижний край и вызывается
    /// клавишей Windows или касанием нижней кромки экрана.
    /// Пока курсор над панелью, она остаётся раскрытой, чтобы не исчезать под рукой.
    /// Здесь считается только цель: движение выполняет <see cref="RenderReveal"/>,
    /// чтобы шаг анимации не зависел от частоты таймера курсора.
    /// </summary>
    private void UpdateReveal()
    {
        var autoHide = (_ownForeground && _hideInOwnProcess) ||
            (_foreignForeground && (_foregroundHwnd == 0 || ShellForeground.IsTaskSwitchUi(_foregroundHwnd))) ||
            PanelOcclusion.IntersectsWindow(new PixelRect(_dockLeft, _dockTop, _dockWidth, _dockHeight));
        if (_movingWindow || (_desktopForeground && !autoHide))
        {
            SetRevealTarget(1);
            return;
        }

        if (_windowSwitch.Pending)
        {
            return;
        }

        if (!_overviewVisible && _windowSwitch.ShouldStayHidden(IsCursorOverBottomHotZone(), autoHide))
        {
            SetRevealTarget(0);
            return;
        }

        var now = DateTimeOffset.UtcNow;

        // Пока открыто меню «Пуск» на рабочем столе, панель не зависит ни от активного
        // окна, ни от курсора: она остаётся частью оболочки под меню.
        if (_overviewVisible)
        {
            SetRevealTarget(1);
            return;
        }

        if (_pinned)
        {
            SetRevealTarget(_suppressed && autoHide ? 0 : 1);
            return;
        }

        // Пока курсор внутри видимого контура панели или у самой кромки экрана,
        // она держится открытой. Проверка идёт по реальному положению окна,
        // поэтому «невидимый» прямоугольник за краем экрана её не удерживает.
        if (IsCursorOverPanel() || IsCursorOverBottomHotZone())
        {
            _cursorExitUntil = now + CursorExitDelay;
        }

        var target = 0.0;

        if (!autoHide)
        {
            target = 1.0;
        }
        else if (now < _revealUntil || now < _cursorExitUntil)
        {
            target = 1.0;
        }

        // «Пуск» и панель задач открываются той же клавишей Windows и перекрывают док.
        // Пока активна оболочка, панель возвращается в верх topmost-слоя — иначе вызов
        // по клавише Windows прятал бы её под меню.
        if (_shellForeground && _reveal > 0.01)
        {
            OverlayWindow.RaiseTopMost(_hwnd);
        }

        SetRevealTarget(_suppressed && autoHide ? 0 : target);
    }

    /// <summary>
    /// Задаёт цель выезда и запускает таймер движения, если он ещё не идёт: в покое панель
    /// не должна будить поток интерфейса каждые 16 мс.
    /// </summary>
    private void SetRevealTarget(double target)
    {
        // Доступность (I5): при «уменьшить движение» панель перескакивает к цели сразу,
        // без кадра анимации и без запуска таймера движения.
        if (_themes.ReduceMotion)
        {
            StopRevealWatch();

            if (_reveal != target)
            {
                _reveal = target;
                ApplyDockPlacement();
            }

            _revealTarget = target;
            return;
        }

        var changed = Math.Abs(_revealTarget - target) > 0.001;
        _revealTarget = target;

        if (!changed && _revealWatch.IsRunning)
        {
            return;
        }

        if (Math.Abs(_reveal - target) < 0.001)
        {
            StopRevealWatch();
            _reveal = target;
            return;
        }

        _revealFrom = _reveal;
        _revealStepStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _revealWatch.Start();
    }

    private void StopRevealWatch() => _revealWatch.Stop();

    /// <summary>
    /// Шаг анимации выезда: прогресс идёт от стартового значения к цели за фиксированное
    /// время с мягкой синусоидальной кривой (ease-in-out). Раньше прогресс умножался на
    /// постоянные 0.25 за кадр таймера курсора (30 кадров/с), из-за чего панель дёргалась:
    /// первые кадры двигали её на четверть пути, последние — на доли пикселя.
    /// </summary>
    private void RenderReveal()
    {
        if (_hwnd == 0)
        {
            _revealWatch.Stop();
            return;
        }

        var target = _revealTarget;

        // Доступность (I5): при «уменьшить движение» панель перескакивает к цели.
        if (_themes.ReduceMotion)
        {
            _reveal = target;
            ApplyDockPlacement();
            _revealWatch.Stop();
            return;
        }

        var duration = target >= _revealFrom ? RevealOpenDuration :
            _windowSwitch.Closing ? TimeSpan.FromMilliseconds(PanelSwitchState.CloseMilliseconds) : RevealCloseDuration;
        var progress = UiFrameLoop.Progress(_revealStepStart, duration.TotalMilliseconds);

        // Синусоидальный ease-in-out: нулевая скорость на обоих концах, поэтому панель
        // не стартует рывком и не «щёлкает» об кромку в конце.
        var eased = UiFrameLoop.Ease(progress);
        _reveal = _revealFrom + ((target - _revealFrom) * eased);

        if (progress >= 1.0)
        {
            _reveal = target;
        }

        ApplyDockPlacement();

        if (progress >= 1.0)
        {
            _revealWatch.Stop();
        }
    }

    /// <summary>
    /// Курсор внутри видимого контура панели. Считается по сохранённому положению с учётом
    /// прогресса выезда: у полностью скрытой панели нет области наведения, иначе невидимый
    /// прямоугольник за краем экрана удерживал бы её открытой.
    /// </summary>
    private bool IsCursorOverPanel()
    {
        if (_dockWidth <= 0 || _reveal <= 0.001 || !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y))
        {
            return false;
        }

        var visibleTop = _dockTop + (int)Math.Round(_dockHeight * (1.0 - _reveal));

        return x >= _dockLeft &&
               x < _dockLeft + _dockWidth &&
               y >= visibleTop &&
               y <= _dockTop + _dockHeight;
    }

    /// <summary>
    /// Курсор у нижней кромки экрана в пределах панели. Зона считается по сохранённому
    /// положению, а не по окну: у полностью скрытого окна координаты отрицательные.
    /// </summary>
    private bool IsCursorOverBottomHotZone()
    {
        if (_dockWidth <= 0 || !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y))
        {
            return false;
        }

        var bottom = _dockTop + _dockHeight;

        return x >= _dockLeft &&
               x < _dockLeft + _dockWidth &&
               y >= bottom - BottomHotZone &&
               y <= bottom;
    }

    /// <summary>
    /// Таймер читает глобальную позицию курсора и, если он над dock, ведёт магнификацию.
    /// Так эффект не зависит от того, доставляет ли WinUI события ввода окну, показанному
    /// без активации. Когда курсор уходит с панели, плитки плавно возвращаются на место.
    /// </summary>
    private void OnCursorWatchTick(object? sender, object e)
    {
        if (_hwnd == 0)
        {
            return;
        }

        UpdateForegroundState();
        UpdateReveal();

        var inside = OverlayWindow.TryGetCursorScreenPosition(out var screenX, out var screenY) &&
            screenX >= _appliedPlacement.X && screenX < _appliedPlacement.X + _appliedPlacement.Width &&
            screenY >= _appliedPlacement.Y && screenY < _appliedPlacement.Y + _appliedPlacement.Height;

        var interval = inside ? ActiveCursorInterval : IdleCursorInterval;
        if (_cursorWatch.Interval != interval)
        {
            _cursorWatch.Interval = interval;
        }

        if (!inside)
        {
            if (_cursorInside)
            {
                _cursorInside = false;
                _lastCursorX = null;
                ResetTiles();
            }
            return;
        }

        _cursorInside = true;
        var clientX = screenX - _appliedPlacement.X;
        if (clientX == _lastCursorX && !_centersDirty)
        {
            return;
        }

        _lastCursorX = clientX;
        var tilesOrigin = Tiles.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        ApplyMagnification(clientX / _deviceScale - tilesOrigin.X);
    }

    /// <summary>
    /// Непрерывная магнификация: на каждое движение курсора каждая плитка получает масштаб и
    /// подъём по гауссову спаду от расстояния до курсора. Плитка под курсором дополнительно
    /// подсвечивается акцентной рамкой. Так dock ведёт себя как в macOS: под курсором
    /// вырастает «горб» из нескольких плиток, а не одна плитка с двумя соседями.
    /// </summary>
    private void ApplyMagnification(double pointerX)
    {
        EnsureTileLayout();

        var maxDelta = HoverScale - 1.0;
        var sigma = MagnifySigma * _layoutScale;
        var count = ViewModel.Items.Count;
        var hovered = -1;

        for (var index = 0; index < count; index++)
        {
            _targetScales[index] = 1.0;
            _targetLifts[index] = 0.0;
            var center = _tileCenters[index];

            if (double.IsNaN(center) || ViewModel.Items[index].IsSeparator)
            {
                continue;
            }

            var distance = Math.Abs(pointerX - center);
            var normalized = distance / sigma;
            var influence = Math.Exp(-(normalized * normalized));
            _targetScales[index] = 1.0 + (maxDelta * influence);
            _targetLifts[index] = HoverLift * _layoutScale * influence;

            if (distance <= _tileHalfWidths[index])
            {
                hovered = index;
            }
        }

        // Сначала раздвигаем соседей, потом анимируем: масштаб и сдвиг должны применяться
        // одним кадром, иначе увеличенная плитка на мгновение наезжает на соседнюю.
        ComputeSpread(_targetScales);

        for (var index = 0; index < count; index++)
        {
            var tile = MagnificationElementAt(index);
            if (tile is null)
            {
                continue;
            }

            var scale = _targetScales[index];
            var lift = _targetLifts[index];
            var offset = _spreadOffsets[index];

            if (Math.Abs(scale - _lastScale[index]) > MagnifyScaleEpsilon ||
                Math.Abs(lift - _lastLift[index]) > MagnifyLiftEpsilon ||
                Math.Abs(offset - _lastOffset[index]) > MagnifyLiftEpsilon)
            {
                _lastScale[index] = scale;
                _lastLift[index] = lift;
                _lastOffset[index] = offset;
                Animate(tile, lift, scale, offset);
            }
        }

        if (hovered != _glowIndex)
        {
            SetGlow(TileAt(_glowIndex), false);
            SetGlow(TileAt(hovered), true);
            _glowIndex = hovered;
        }
    }

    /// <summary>
    /// Раздвигает плитки на время магнификации. Слота плитки (34 DIP) с запасом 4 DIP мало
    /// для увеличенной до 1.2 плитки (40,8 DIP), поэтому соседи получают сдвиг по X ровно
    /// настолько, чтобы между ними остался штатный зазор. Суммарный прирост ленты
    /// компенсируется симметрично, и «горб» остаётся на месте курсора, а не уезжает вправо.
    /// </summary>
    private void ComputeSpread(double[] scales)
    {
        var count = _spreadOffsets.Length;
        var previousRight = double.NegativeInfinity;
        var originalRight = 0.0;

        for (var index = 0; index < count; index++)
        {
            var left = _slotLefts[index];
            var width = _slotWidths[index];
            var center = left + (width / 2);
            var half = (width / 2) * scales[index];
            var desiredLeft = center - half;
            var actualLeft = Math.Max(desiredLeft, previousRight + Gap);

            _spreadOffsets[index] = actualLeft - desiredLeft;
            previousRight = actualLeft + (half * 2);
            originalRight = left + width;
        }

        var growth = Math.Max(0, previousRight - originalRight);

        for (var index = 0; index < count; index++)
        {
            _spreadOffsets[index] -= growth / 2;
        }
    }

    private void OnTilesSizeChanged(object sender, SizeChangedEventArgs e) => _centersDirty = true;

    /// <summary>
    /// Пересчитывает кэш центров и полуширин плиток в координатах <see cref="Tiles"/>. Вызывается
    /// лениво из <see cref="ApplyMagnification"/>: к моменту движения курсора раскладка готова,
    /// а после изменения состава плиток (<see cref="_centersDirty"/>) кэш обновляется один раз.
    /// </summary>
    private void EnsureTileLayout()
    {
        var count = ViewModel.Items.Count;

        if (!_centersDirty && _tileCenters.Length == count)
        {
            return;
        }

        _tileCenters = new double[count];
        _tileHalfWidths = new double[count];
        _lastScale = new double[count];
        _lastLift = new double[count];
        _lastOffset = new double[count];
        _spreadOffsets = new double[count];
        _slotLefts = new double[count];
        _slotWidths = new double[count];
        _targetScales = new double[count];
        _targetLifts = new double[count];

        for (var index = 0; index < count; index++)
        {
            _lastScale[index] = 1.0;
            _tileCenters[index] = double.NaN;

            // Слот нужен и для разделителя: у него нет плитки, но место в ленте он занимает,
            // и сдвиг соседей должен это учитывать.
            if (Tiles.ContainerFromIndex(index) is FrameworkElement container)
            {
                var slotOrigin = container.TransformToVisual(Tiles).TransformPoint(new Point(0, 0));
                _slotLefts[index] = slotOrigin.X;
                _slotWidths[index] = container.ActualWidth;
            }

            if (TileAt(index) is not { } tile)
            {
                continue;
            }

            var origin = tile.TransformToVisual(Tiles).TransformPoint(new Point(0, 0));
            _tileCenters[index] = origin.X + (tile.ActualWidth / 2);
            _tileHalfWidths[index] = tile.ActualWidth / 2;

            if (_slotWidths[index] <= 0)
            {
                // Контейнер ещё не создан: слот восстанавливается по самой плитке.
                _slotLefts[index] = origin.X;
                _slotWidths[index] = tile.ActualWidth;
            }
        }

        _centersDirty = false;
    }

    private Border? _bouncingTile;
    private Storyboard? _bounce;

    private async void OnTileTapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not Border { DataContext: DockItemViewModel item } tile)
        {
            return;
        }

        e.Handled = true;
        PlayPress(tile);

        try
        {
            await ViewModel.ActivateItemAsync(item);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: launching '{item.Key}' failed. {exception}");
        }
    }

    /// <summary>
    /// Отклик на нажатие: плитка коротко проседает и возвращается. Работает независимо от
    /// состояния наведения, поэтому клик виден и тогда, когда магнификация уже сброшена.
    /// </summary>
    private void CloseDockWindows(DockItemViewModel item, bool all)
    {
        var windows = ViewModel.GetWindows(item);
        if (windows.Count == 0)
        {
            return;
        }

        if (!_closed)
        {
            ViewModel.CloseWindows(all ? windows : [windows[0]]);
        }
    }
    private void PlayPress(Border tile)
    {
        if (_themes.ReduceMotion)
        {
            return;
        }

        _bounce?.Stop();
        _bouncingTile = tile;
        var (_, translate) = EnsureTransforms(tile);
        var animation = new DoubleAnimationUsingKeyFrames();
        // Two diminishing hops use the same transform as the dock magnification.
        foreach (var (time, offset) in new[] { (0, 0), (85, -12), (175, 0), (240, -6), (360, 0) })
        {
            animation.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(time)),
                Value = offset * _layoutScale,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
        }

        Storyboard.SetTarget(animation, translate);
        Storyboard.SetTargetProperty(animation, nameof(TranslateTransform.Y));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        _bounce = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (ReferenceEquals(_bounce, storyboard))
            {
                _bounce = null;
                _bouncingTile = null;
                translate.Y = 0;
                _centersDirty = true;
                Array.Fill(_lastLift, double.PositiveInfinity);
            }
        };
        storyboard.Begin();
    }

    /// <summary>
    /// Клавиатурный путь к плитке (I5): Enter или пробел активируют приложение так же, как
    /// клик мышью. Контекстное меню открывается Shift+F10 или клавишей меню — стандартным
    /// путём WinUI, поэтому отдельная обработка не нужна.
    /// </summary>
    private async void OnTileKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not Border { DataContext: DockItemViewModel item } tile)
        {
            return;
        }

        if (e.Key is not (VirtualKey.Enter or VirtualKey.Space))
        {
            return;
        }

        e.Handled = true;
        PlayPress(tile);

        try
        {
            await ViewModel.ActivateItemAsync(item);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: launching '{item.Key}' failed. {exception}");
        }
    }

    /// <summary>
    /// Кольцо фокуса плитки (доступность, I5). Плитка — обычная рамка, у которой нет
    /// встроенного фокус-визуала WinUI, поэтому кольцо включается вручную по событиям фокуса.
    /// </summary>
    private void OnTileGotFocus(object sender, RoutedEventArgs e) => SetFocusRing(sender as Border, visible: true);

    private void OnTileLostFocus(object sender, RoutedEventArgs e) => SetFocusRing(sender as Border, visible: false);

    /// <summary>
    /// Показывает или прячет кольцо фокуса плитки. Кольцо лежит последним потомком
    /// содержимого плитки и опознаётся по имени, заданному в разметке.
    /// </summary>
    private static void SetFocusRing(Border? tile, bool visible)
    {
        if (tile?.Child is not Grid content)
        {
            return;
        }

        foreach (var child in content.Children)
        {
            if (child is Border { Name: "FocusRing" } ring)
            {
                ring.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
        }
    }

    /// <summary>
    /// Плитка приложения по контекстному меню закрепляется или открепляется. Меню требует
    /// активации, поэтому окно временно разрешает перехват фокуса и снова запрещает его
    /// после закрытия меню.
    /// </summary>
    private void OnTileRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not Border { DataContext: DockItemViewModel item } tile)
        {
            return;
        }

        e.Handled = true;
        ResetTiles();

        OverlayWindow.SetNonActivating(_hwnd, false);
        Activate();

        var flyout = new MenuFlyout();

        if (item.IsStart)
        {
            var open = new MenuFlyoutItem { Text = "Открыть Glaze Shell" };
            open.Click += (_, _) => OnActivateRequested(this, EventArgs.Empty);
            flyout.Items.Add(open);
        }
        else if (item.IsFolder || item.IsTrash)
        {
            var open = new MenuFlyoutItem { Text = "Открыть" };
            open.Click += async (_, _) => await ViewModel.ActivateItemAsync(item);
            flyout.Items.Add(open);
        }
        else if (item.ApplicationId is not null)
        {
            var toggle = new MenuFlyoutItem { Text = item.PinLabel };
            toggle.Click += (_, _) => ViewModel.TogglePinned(item);
            flyout.Items.Add(toggle);

            if (item.IsRunning)
            {
                var focus = new MenuFlyoutItem { Text = "Переключиться на окно" };
                focus.Click += async (_, _) => await ViewModel.ActivateItemAsync(item);
                flyout.Items.Add(focus);
            }
            else
            {
                var open = new MenuFlyoutItem { Text = "Открыть" };
                open.Click += async (_, _) => await ViewModel.ActivateItemAsync(item);
                flyout.Items.Add(open);
            }

            ApplicationContextMenu.AddFileActions(flyout, item.ExecutablePath);
            AppendCloseActions(flyout, item);
        }
        else
        {
            return;
        }

        _contextFlyout = flyout;

        flyout.Closed += (_, _) =>
        {
            _contextFlyout = null;
            OverlayWindow.SetNonActivating(_hwnd, true);
            ResetTiles();
        };

        flyout.ShowAt(tile, new FlyoutShowOptions { Position = e.GetPosition(tile) });
    }

    /// <summary>
    /// Пункты закрытия окон приложения: «Закрыть окно» и «Закрыть все окна». Оба пункта
    /// показываются только у запущенного приложения; «все окна» — когда их больше одного.
    /// </summary>
    private void AppendCloseActions(MenuFlyout flyout, DockItemViewModel item)
    {
        if (!item.IsRunning)
        {
            return;
        }

        var windows = ViewModel.GetWindows(item);

        if (windows.Count == 0)
        {
            return;
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var close = new MenuFlyoutItem { Text = "Закрыть окно" };
        close.Click += (_, _) => CloseDockWindows(item, all: false);
        flyout.Items.Add(close);

        if (windows.Count > 1)
        {
            var closeAll = new MenuFlyoutItem { Text = $"Закрыть все окна ({windows.Count})" };
            closeAll.Click += (_, _) => CloseDockWindows(item, all: true);
            flyout.Items.Add(closeAll);
        }
    }

    /// <summary>
    /// Light dismiss контекстного меню: клик по другой части экрана деактивирует окно,
    /// и меню закрывается вместе с ним. Без этого меню оставалось бы висеть, потому что
    /// dock показан без активации и не получает клики за своими границами.
    /// </summary>
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            return;
        }

        _contextFlyout?.Hide();
    }

    /// <summary>
    /// Плитка приложения по индексу: шаблон элемента содержит плитку-<see cref="Border"/>,
    /// которая и находится обходом визуального дерева.
    /// </summary>
    private Border? TileAt(int index)
    {
        if (index < 0 || index >= ViewModel.Items.Count)
        {
            return null;
        }

        return Tiles.ContainerFromIndex(index) is DependencyObject container ? FindTile(container) : null;
    }

    private static Border? FindTile(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);

        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);

            // Плитка опознаётся по имени из разметки: сравнение по ширине ломалось, стоило
            // поправить размер в XAML, и магнификация молча переставала работать.
            if (child is Border { Name: "TileBorder" } border)
            {
                return border;
            }

            if (FindTile(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private void ResetTiles()
    {
        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            var tile = TileAt(index);
            Animate(MagnificationElementAt(index), 0, 1.0, 0);
            SetGlow(tile, false);
        }

        for (var index = 0; index < _lastScale.Length; index++)
        {
            _lastScale[index] = 1.0;
            _lastLift[index] = 0.0;
            _lastOffset[index] = 0.0;
        }

        _glowIndex = -1;
    }

    /// <summary>
    /// Подъём, масштаб и горизонтальный сдвиг выполняются визуальным слоем: масштаб —
    /// <see cref="ScaleTransform"/>, подъём и раздвижение — <see cref="TranslateTransform"/>.
    /// Сдвиг по X нужен, чтобы увеличенная плитка не наезжала на соседнюю: обычная раскладка
    /// StackPanel об этом не знает. Все три свойства анимируются одной длительностью, поэтому
    /// плитка реагирует плавно и предсказуемо.
    /// </summary>
    private FrameworkElement? MagnificationElementAt(int index) =>
        ViewModel.Items[index].IsSeparator
            ? Tiles.ContainerFromIndex(index) as FrameworkElement
            : TileAt(index);

    private void Animate(FrameworkElement? tile, double lift, double scale, double offsetX)
    {
        if (tile is not null && ReferenceEquals(_bouncingTile, tile))
        {
            return;
        }

        if (tile is null)
        {
            return;
        }

        var (scaleTransform, translateTransform) = EnsureTransforms(tile);

        // Доступность (I5): при «уменьшить движение» плитка перескакивает к целевому виду
        // мгновенно, без Storyboard и плавных переходов.
        if (_themes.ReduceMotion)
        {
            scaleTransform.ScaleX = scale;
            scaleTransform.ScaleY = scale;
            translateTransform.Y = -lift;
            translateTransform.X = offsetX;
            return;
        }

        var duration = HoverDuration;
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var scaleAnimationX = new DoubleAnimation
        {
            To = scale,
            Duration = duration,
            EasingFunction = easing,
        };
        Storyboard.SetTarget(scaleAnimationX, scaleTransform);
        Storyboard.SetTargetProperty(scaleAnimationX, nameof(ScaleTransform.ScaleX));

        var scaleAnimationY = new DoubleAnimation
        {
            To = scale,
            Duration = duration,
            EasingFunction = easing,
        };
        Storyboard.SetTarget(scaleAnimationY, scaleTransform);
        Storyboard.SetTargetProperty(scaleAnimationY, nameof(ScaleTransform.ScaleY));

        var liftAnimation = new DoubleAnimation
        {
            To = -lift,
            Duration = duration,
            EasingFunction = easing,
        };
        Storyboard.SetTarget(liftAnimation, translateTransform);
        Storyboard.SetTargetProperty(liftAnimation, nameof(TranslateTransform.Y));

        var spreadAnimation = new DoubleAnimation
        {
            To = offsetX,
            Duration = duration,
            EasingFunction = easing,
        };
        Storyboard.SetTarget(spreadAnimation, translateTransform);
        Storyboard.SetTargetProperty(spreadAnimation, nameof(TranslateTransform.X));

        var storyboard = new Storyboard();
        storyboard.Children.Add(scaleAnimationX);
        storyboard.Children.Add(scaleAnimationY);
        storyboard.Children.Add(liftAnimation);
        storyboard.Children.Add(spreadAnimation);
        storyboard.Begin();
    }

    /// <summary>
    /// Акцент вокруг плитки под курсором. Ореол по дизайну требует размытия тени, которого у
    /// обычных элементов нет: плитка под курсором получает акцентную рамку. Вне наведения
    /// рамки нет вовсе — контур остаётся только у региона окна, поэтому стекло не обрастает
    /// серыми ободками, а «стеклянность» даёт одно преломление Acrylic-фона.
    /// </summary>
    private static void SetGlow(Border? tile, bool active)
    {
        if (tile is null)
        {
            return;
        }

        tile.BorderBrush = active ? ResourceBrush("GlazeAccentBrush") : null;
        tile.BorderThickness = new Thickness(active ? 2 : 0);
    }

    private static Brush? ResourceBrush(string key) =>
        Application.Current.Resources.TryGetValue(key, out var resource) && resource is Brush brush
            ? brush
            : null;

    /// <summary>
    /// Возвращает пару трансформаций плитки (масштаб + перенос), создавая
    /// <see cref="TransformGroup"/> при первом обращении. Масштаб растёт от нижней кромки
    /// (<see cref="ScaleTransform.CenterY"/> = 1), поэтому плитка «тянется» вверх, как в dock
    /// macOS, а не раздувается в обе стороны. Композиция из двух преобразований нужна потому,
    /// что Storyboard адресует одно свойство за анимацию: <c>ScaleX</c> и <c>Y</c> — разные
    /// элементы группы.
    /// </summary>
    private static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransforms(FrameworkElement tile)
    {
        if (tile.RenderTransform is TransformGroup { Children.Count: >= 2 } group
            && group.Children[0] is ScaleTransform scale
            && group.Children[1] is TranslateTransform translate)
        {
            return (scale, translate);
        }

        tile.RenderTransformOrigin = new Point(0.5, 1.0);
        var newScale = new ScaleTransform();
        var newTranslate = new TranslateTransform();
        var newGroup = new TransformGroup();
        newGroup.Children.Add(newScale);
        newGroup.Children.Add(newTranslate);
        tile.RenderTransform = newGroup;
        return (newScale, newTranslate);
    }
}
