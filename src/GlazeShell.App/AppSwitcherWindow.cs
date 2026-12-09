using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.App.Presentation;
using GlazeShell.Windows.Applications;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.App.Theming;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
using GlazeShell.Core.Theming;
using GlazePalette = GlazeShell.App.Theming.GlazePalette;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace GlazeShell.App;

internal readonly record struct OverviewDesktopDrop(Guid Desktop, int EdgeDirection = 0, bool Create = false);
internal readonly record struct OverviewPanelPalette(global::Windows.UI.Color Fill, global::Windows.UI.Color Primary,
    global::Windows.UI.Color Secondary, global::Windows.UI.Color Accent);

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The Window.Closed handler disposes the edge cue.")]
internal sealed partial class AppSwitcherWindow : Window
{
    private const double Gap = 18;
    private const double CardGap = 14;
    private const double MaxCardGap = 22;
    private const double PreviewCornerRadius = 9;
    private const double TitleHeight = 30;
    private const double DesktopStripHeight = 172;
    private const double CompactTopBarHeight = 30;
    private bool _desktopDetailsVisible;
    private double _overviewHeaderSpace;
    private int _previewBarBottom;
    private Rect? _desktopPanelFootprint;
    private double CardTop => !_desktopDetailsVisible ? 0 : _persistentOverview ? TaskDesktopStripHeight : DesktopStripHeight;
    private const double DesktopTopPadding = 44;
    private const double ResizeGripSize = 28;
    private const double CloseButtonSize = 26;
    private const double CloseButtonInset = 4;
    private const double StatusHeight = 26;
    private const int MaxColumns = 4;
    private const double TabRowTolerance = 60;

    private readonly ThemeApplicator _themes;
    private readonly Image _wallpaper = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    private readonly Grid _overviewChrome = new();
    private string? _wallpaperPath;
    private int _wallpaperLoadVersion;
    private readonly Canvas _cards = new();
    private readonly StackPanel _desktops = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        Spacing = Gap,
    };
    private readonly Grid _desktopStrip = new();
    private readonly ScrollViewer _desktopScroll;
    private readonly Func<RectInt32?> _getDockBounds;
    internal Func<IReadOnlyList<PixelRect>>? GetOverviewBarBounds { get; set; }
    private readonly JsonUserDataStore _store;
    private readonly FileLogger _logger;
    private bool _placementsDirty;
    private readonly SolidColorBrush _overviewFill = new();
    private readonly SolidColorBrush _overviewPrimary = new();
    private readonly SolidColorBrush _overviewSecondary = new();
    private readonly SolidColorBrush _overviewOutline = new();
    private readonly SolidColorBrush _overviewBase = new();
    private readonly SolidColorBrush _overviewShade = new();
    private global::Windows.UI.Color _overviewSelectedFill;
    private readonly SolidColorBrush _overviewSelectedInk = new();
    private readonly SolidColorBrush _overviewAccent = new();
    private readonly SolidColorBrush _overviewOnAccent = new();
    internal bool ShowHints { get; set; }
    private readonly List<(Guid Id, Border Frame, Brush? Original)> _desktopChoices = [];
    private int _desktopChoice = -1;
    private readonly List<DesktopHoverCard> _desktopHoverCards = [];
    private DesktopHoverCard? _pointedDesktop;
    private PreviewTile? _pointedTile;
    private readonly SolidColorBrush _overviewHoverFill = new();
    private readonly SolidColorBrush _overviewActionPressedFill = new();
    private sealed record DesktopHoverCard(FrameworkElement HitArea, Border Caption, Brush RestFill,
        Brush HoverFill, Border? Frame, Brush? RestOutline, Brush HoverOutline);
    private int? _tabReturnIndex;
    internal bool HasDesktopSelection => _desktopChoice >= 0;
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
    private readonly Dictionary<(string Monitor, long Window, int ProcessId), Rect> _customBounds = [];
    private readonly Dictionary<string, BitmapImage> _desktopWallpapers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IconPixels?>> _desktopIconRequests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<double?>> _desktopLightSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PreviewTile> _tiles = [];
    private readonly DispatcherQueueTimer _pointerTimer;
    private readonly UiFrameLoop _motion;
    private readonly DesktopEdgeCue _dropEdgeCue = new();
    private IReadOnlyList<VirtualDesktopSlot> _dropDesktops = [];
    private OverviewDesktopDrop? _hoveredDrop;
    private long _dropCueStarted;
    private bool _dropCueSettled;
    private Border? _highlightedDesktop;
    private string? _dropHintBackup;
    private readonly nint _hwnd;
    private IReadOnlyList<SwitchableWindow> _windows = [];
    private string _monitorId = string.Empty;
    private RectInt32 _screen;
    private double _width;
    private double _height;
    private double _scale = 1;
    private int _perPage = 1;
    private int _page = -1;
    private bool _leftDown;
    private readonly List<(Button Button, Action Invoke)> _desktopActions = [];
    private Button? _actionPressed;
    private Button? _lastAction;
    private long _lastActionAt;
    private PreviewTile? _pressed;
    private Point _pressPoint;
    private Rect _pressBounds;
    private bool _dragging;
    private bool _resizing;
    private int _tileZIndex;
    private readonly Dictionary<(long Handle, int ProcessId), int> _previewOrder = [];
    private int _selectedIndex = -1;
    private long _appearAt;
    private long _pageAt;
    private long _commitAt;
    private long _revealAt;
    private long _revealFadeAt;
    private double _revealFadeFrom;
    private bool _revealPreviewsRemoved;
    private int _revealX;
    private int _revealY;
    private PixelRect? _lastRevealHole;
    private bool _revealRegionApplied;
    private TaskCompletionSource? _revealCompletion;
    private Func<bool>? _canContinueReveal;
    private bool _commitHandoff;
    private readonly DispatcherQueueTimer _previewRetry;
    private readonly Dictionary<PreviewWindowIdentity, (WindowPreviewFrame Frame, long CapturedAt)> _previewFrames = [];
    private Task<WindowPreviewFrame?>? _frameCapture;
    private PreviewWindowIdentity _captureWindow;
    private int _captureCursor;
    private long _selectionAt;
    private double _commitOpacity;
    private double _previewOpacity = 1;
    private bool _presenting;
    private bool _selectionAnimating;
    private TaskCompletionSource<bool>? _desktopConfirmation;
    private bool _editingDesktop;
    private PixelRect? _desktopDialogBounds;

    public AppSwitcherWindow(
        ThemeApplicator themes, Func<RectInt32?> getDockBounds, JsonUserDataStore store, FileLogger logger)
    {
        _themes = themes;
        _getDockBounds = getDockBounds;
        _store = store;
        _logger = logger;
        foreach (var placement in _store.LoadOverviewPlacements())
        {
            _customBounds[(placement.MonitorId, placement.WindowHandle, placement.ProcessId)] =
                new Rect(placement.X, placement.Y, placement.Width, placement.Height);
        }
        _desktopStrip.Children.Add(_desktops);
        var root = new Grid { Background = _overviewBase };
        root.Children.Add(_wallpaper);
        var shade = new Border
        {
            Background = _overviewShade,
            IsHitTestVisible = false,
        };
        root.Children.Add(shade);
        root.Children.Add(_overviewChrome);
        _overviewChrome.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        _overviewChrome.RowDefinitions.Add(new RowDefinition());

        _desktopScroll = new ScrollViewer
        {
            Content = _desktopStrip,
            Visibility = Visibility.Collapsed,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(Gap, DesktopTopPadding, Gap, 0),
        };
        _desktopScroll.ViewChanged += (_, _) => OnTaskDesktopScrolled();
        AttachTaskDesktopTray(_overviewChrome);
        _overviewChrome.Children.Add(_desktopScroll);
        Grid.SetRow(_cards, 1);
        _overviewChrome.Children.Add(_cards);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        _status.VerticalAlignment = VerticalAlignment.Bottom;
        _status.IsHitTestVisible = false;
        _status.Margin = new Thickness(Gap, 0, Gap, 4);
        _status.Foreground = _overviewPrimary;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var statusBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(Gap, 0, Gap, 4),
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(8),
            Background = _overviewFill,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = _status,
        };
        Grid.SetRow(statusBadge, 1);
        _overviewChrome.Children.Add(statusBadge);
        statusBadge.Visibility = Visibility.Collapsed;
        _status.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
            statusBadge.Visibility = string.IsNullOrEmpty(_status.Text) || (!ShowHints && !_status.Text.StartsWith("Не удалось", StringComparison.Ordinal)) ? Visibility.Collapsed : Visibility.Visible);
        _status.Margin = new Thickness(0);
        themes.ApplyFromSettings(root, root);
        SystemBackdrop = themes.CreatePanelBackdrop(PanelSurface.TopBar);
        root.PreviewKeyDown += OnPersistentOverviewTab;
        root.PreviewKeyDown += OnPersistentOverviewKeyDown;
        Content = root;
        Title = "Glaze Shell — Обзор окон";
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: true);
        OverlayWindow.SetNonActivating(_hwnd, true);
        OverlayWindow.UseRoundedCorners(_hwnd);
        _pointerTimer = DispatcherQueue.CreateTimer();
        _pointerTimer.Interval = TimeSpan.FromMilliseconds(16);
        _pointerTimer.Tick += OnPointerTick;
        _previewRetry = DispatcherQueue.CreateTimer();
        _previewRetry.Interval = TimeSpan.FromMilliseconds(250);
        _previewRetry.IsRepeating = true;
        _previewRetry.Tick += (_, _) => OnPreviewTick();
        _motion = new UiFrameLoop(DispatcherQueue, UpdateAnimation);
        Closed += (_, _) =>
        {
            _wallpaperLoadVersion++;
            _motion.Stop();
            _pointerTimer.Stop();
            _previewRetry.Stop();
            _pointerTimer.Tick -= OnPointerTick;
            ClearDropFeedback();
            _dropEdgeCue.Dispose();
            ClearTaskDesktopScenes();
            ClearThumbnails();
            (SystemBackdrop as IDisposable)?.Dispose();
        };
    }

    private bool _persistentOverview;
    internal event Action? PersistentDismissRequested;
    internal event Action? PersistentSelectRequested;
    internal event Action<int, bool>? PersistentMoveRequested;
    public event Action<int>? ItemActivated;
    internal event Action<SwitchableWindow>? ItemCloseRequested;
    internal event Action? PersistentCloseRequested;
    internal event Action? PreviewInteractionCompleted;
    internal Action<nint>? KeepPanelsAbove { get; set; }
    internal bool HasPressedPreview => _pressed is not null;

    public event Action<VirtualDesktopSlot, bool>? EditDesktopRequested;

    public event Action<Guid>? DesktopSwitchRequested;
    internal Func<int, OverviewDesktopDrop, bool>? MovePreviewToDesktop { get; set; }
    internal Func<bool>? CanMovePreviewToDesktop { get; set; }
    internal Func<double, double, Guid?>? FindTopBarDesktop { get; set; }
    internal Action<Guid?>? HighlightTopBarDesktop { get; set; }
    private readonly Dictionary<Guid, (FrameworkElement Card, Border Badge)> _desktopDropTargets = [];
    private FrameworkElement? _currentDesktopDropCard;
    private bool _dropReady;

    public event Action? DesktopListChanged;

    private int Columns { get; set; } = 1;

    public bool ShowOverview(IReadOnlyList<SwitchableWindow> windows, int selectedIndex, MonitorInfo monitor, bool compactDesktopStrip, bool persistent = false)
    {
        if (_presenting) HideOverview();
        _desktopChoice = -1;
        _overviewHeaderSpace = 0;
        _persistentOverview = persistent;
        var bounds = monitor.Bounds;
        _scale = monitor.ScaleFactor;
        _monitorId = monitor.Id;
        _screen = new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        AppWindow.MoveAndResize(_screen);
        if (_revealRegionApplied && !OverlayWindow.ResetRevealCutout(_hwnd, bounds.Width, bounds.Height))
            return false;
        _width = bounds.Width / _scale;
        _height = bounds.Height / _scale;
        UpdateWallpaper();
        UpdateOverviewPalette();
        var desktops = VirtualDesktopStrip.Read();
        if (desktops.FirstOrDefault(desktop => desktop.IsCurrent)?.Id is { } currentDesktop)
        {
            _ = VirtualDesktopStrip.PlaceWindowOnDesktop(_hwnd, currentDesktop);
        }

        _pageAt = 0;
        _commitAt = 0;
        _commitHandoff = false;
        _revealPreviewsRemoved = false;
        _previewOpacity = _themes.ReduceMotion ? 1 : 0;
        ((UIElement)Content).Opacity = 1;
        _overviewChrome.Opacity = _previewOpacity;
        _windows = windows;
        SetDesktopDetails(persistent || !compactDesktopStrip, desktops);
        Refresh(windows, selectedIndex);
        if (!persistent && !OverlayWindow.IsAltKeyDown())
        {
            HideOverview();
            return false;
        }

        ((FrameworkElement)Content).UpdateLayout();
        _presenting = true;
        _captureCursor = Math.Max(0, _tiles.FindIndex(tile => tile.Index == selectedIndex));
        OnPreviewTick();
        _appearAt = _themes.ReduceMotion ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        OverlayWindow.ShowWithoutActivation(_hwnd);
        OverlayWindow.RaiseTopMost(_hwnd);
        _actionPressed = null;
        _leftDown = OverlayWindow.IsLeftButtonDown();
        if (persistent)
        {
            OverlayWindow.SetNonActivating(_hwnd, false);
            Activate();
            _ = OverlayWindow.ActivateForInput(_hwnd);
            if (Content is Grid root)
            {
                root.IsTabStop = true;
                _ = root.Focus(FocusState.Programmatic);
            }
        }
        _previewRetry.Start();
        _pointerTimer.Start();
        if (_appearAt != 0) _motion.Start();
        return true;
    }

    internal Action<int>? PersistentTabRequested { get; set; }
    internal Func<string, global::Windows.UI.Color?>? GetAttachedBarFill { get; set; }
    internal Func<string, OverviewPanelPalette?>? GetAttachedBarPalette { get; set; }
    internal Func<bool>? IsPointerOverDockPreview { get; set; }
    private OverviewPanelPalette? _attachedPanelPalette;

    private void OnPersistentOverviewTab(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (args.Key != global::Windows.System.VirtualKey.Tab || !_persistentOverview || !_presenting ||
            _commitHandoff || _editingDesktop ||
            IsOverviewKeyDown(global::Windows.System.VirtualKey.Control) ||
            IsOverviewKeyDown(global::Windows.System.VirtualKey.Menu) ||
            IsOverviewKeyDown(global::Windows.System.VirtualKey.LeftWindows) ||
            IsOverviewKeyDown(global::Windows.System.VirtualKey.RightWindows)) return;

        args.Handled = true;
        PersistentTabRequested?.Invoke(IsOverviewKeyDown(global::Windows.System.VirtualKey.Shift) ? -1 : 1);
    }

    private static bool IsOverviewKeyDown(global::Windows.System.VirtualKey key) =>
        (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key) &
            global::Windows.UI.Core.CoreVirtualKeyStates.Down) != 0;

    private void SelectDesktopChoice(int index)
    {
        if (HasDesktopSelection)
        {
            var previous = _desktopChoices[_desktopChoice];
            previous.Frame.BorderBrush = _pointedDesktop is { } pointed && pointed.Frame == previous.Frame
                ? pointed.HoverOutline : previous.Original;
            AnimateTaskDesktopChoice(previous.Frame, false);
        }
        _desktopChoice = index;
        if (HasDesktopSelection)
        {
            var frame = _desktopChoices[index].Frame;
            frame.BorderBrush = _themes.HighContrast ? _overviewPrimary : _overviewAccent;
            AnimateTaskDesktopChoice(frame, true);
            frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = !_themes.ReduceMotion });
        }
        UpdateSelection(snap: true);
    }

    internal bool NavigateDesktopTab(int selectedIndex, int direction)
    {
        if (_desktopChoices.Count == 0) return false;
        if (HasDesktopSelection)
        {
            var next = _desktopChoice + direction;
            if (_windows.Count == 0) next = (next + _desktopChoices.Count) % _desktopChoices.Count;
            if (next < 0 || next >= _desktopChoices.Count)
            {
                SelectDesktopChoice(-1);
                var page = direction > 0 ? 0 : (_windows.Count - 1) / _perPage;
                if (_page != page) ShowPage(page);
                var tiles = GetTilesInReadingOrder();
                if (tiles.Count > 0) _tabReturnIndex = (direction > 0 ? tiles[0] : tiles[^1]).Index;
                return false;
            }
            SelectDesktopChoice(next);
            return true;
        }

        var order = GetTilesInReadingOrder();
        if (order.Count > 0 && (direction > 0
            ? (_page + 1) * _perPage < _windows.Count || order[^1].Index != selectedIndex
            : _page > 0 || order[0].Index != selectedIndex)) return false;
        SelectDesktopChoice(direction > 0 ? 0 : _desktopChoices.Count - 1);
        return true;
    }

    private void OnPersistentOverviewKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs args)
    {
        if (!_persistentOverview || !_presenting || _commitHandoff || _editingDesktop)
            return;

        var control = IsOverviewKeyDown(global::Windows.System.VirtualKey.Control);
        if (args.Key is global::Windows.System.VirtualKey.Left or global::Windows.System.VirtualKey.Right &&
            (control || HasDesktopSelection))
        {
            args.Handled = true;
            var direction = args.Key == global::Windows.System.VirtualKey.Left ? -1 : 1;
            if (!control) NavigateDesktopTab(_selectedIndex, direction);
            else if (VirtualDesktopStrip.AdjacentDesktop(VirtualDesktopStrip.Read(), direction) is { } target)
            {
                if (!IsOverviewKeyDown(global::Windows.System.VirtualKey.Shift)) DesktopSwitchRequested?.Invoke(target);
                else if (_selectedIndex >= 0 && CanMovePreviewToDesktop?.Invoke() == true &&
                    MovePreviewToDesktop?.Invoke(_selectedIndex, new OverviewDesktopDrop(target)) != true)
                    _status.Text = "Не удалось подтвердить перенос окна.";
            }
            return;
        }
        switch (args.Key)
        {
            case global::Windows.System.VirtualKey.Q or global::Windows.System.VirtualKey.Delete
                when !control && !IsOverviewKeyDown(global::Windows.System.VirtualKey.Menu):
                if (!args.KeyStatus.WasKeyDown) PersistentCloseRequested?.Invoke();
                break;
            case global::Windows.System.VirtualKey.R when !control && !IsOverviewKeyDown(global::Windows.System.VirtualKey.Menu):
                ResetLayout(_selectedIndex);
                break;
            case global::Windows.System.VirtualKey.Enter when HasDesktopSelection:
                DesktopSwitchRequested?.Invoke(_desktopChoices[_desktopChoice].Id);
                break;
            case global::Windows.System.VirtualKey.Escape:
                PersistentDismissRequested?.Invoke();
                break;
            case global::Windows.System.VirtualKey.Enter:
                PersistentSelectRequested?.Invoke();
                break;
            case global::Windows.System.VirtualKey.Left:
                PersistentMoveRequested?.Invoke(-1, false);
                break;
            case global::Windows.System.VirtualKey.Right:
                PersistentMoveRequested?.Invoke(1, false);
                break;
            case global::Windows.System.VirtualKey.Up:
                PersistentMoveRequested?.Invoke(-1, true);
                break;
            case global::Windows.System.VirtualKey.Down:
                PersistentMoveRequested?.Invoke(1, true);
                break;
            default:
                return;
        }

        args.Handled = true;
    }

    private void SetDesktopDetails(bool visible, IReadOnlyList<VirtualDesktopSlot> desktops)
    {
        _desktopDetailsVisible = visible;
        var showTray = visible && _persistentOverview;
        _taskDesktopTray.Visibility = showTray ? Visibility.Visible : Visibility.Collapsed;
        _taskDesktopHeader.Visibility = showTray && _attachedPanelPalette is null ? Visibility.Visible : Visibility.Collapsed;
        var viewportPadding = showTray ? Gap + TaskViewGeometry.TrayPadding : Gap;
        _desktopStrip.MinWidth = Math.Max(0, _width - 2 * viewportPadding);
        _desktopScroll.Padding = new Thickness(viewportPadding,
            showTray ? TaskViewGeometry.PreviewTop : DesktopTopPadding, viewportPadding, 0);
        _desktopScroll.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _overviewChrome.RowDefinitions[0].Height = new GridLength(CardTop);
        if (visible)
        {
            PopulateDesktops(desktops, _windows);
        }
        else ClearTaskDesktopScenes();
    }

    public void Refresh(IReadOnlyList<SwitchableWindow> windows, int selectedIndex)
    {
        _windows = windows;
        _page = -1;
        UpdatePreviewBarClip();
        _desktopPanelFootprint = ReadDesktopPanelFootprint();
        _overviewHeaderSpace = _desktopDetailsVisible ? 0 :
            OverviewHeaderReservation.Grow(_overviewHeaderSpace, CompactTopBarHeight, _desktopPanelFootprint?.Bottom, Gap);
        var usableHeight = Math.Max(1, AutomaticHeight - _overviewHeaderSpace);
        var fittedColumns = (int)Math.Round(Math.Sqrt(windows.Count * _width / (1.6 * usableHeight)));
        Columns = Math.Clamp(fittedColumns, 1, Math.Min(MaxColumns, Math.Max(1, (int)(_width / 245))));
        var rows = Math.Clamp((int)(usableHeight / 150), 1, 3);
        _perPage = Columns * rows;
        SetSelection(selectedIndex);
    }

    internal void RefreshAfterDesktopEdit(IReadOnlyList<SwitchableWindow> windows, int selectedIndex)
    {
        var desktops = VirtualDesktopStrip.Read();
        if (desktops.FirstOrDefault(desktop => desktop.IsCurrent)?.Id is { } current)
        {
            _ = VirtualDesktopStrip.PlaceWindowOnDesktop(_hwnd, current);
        }
        if (_desktopDetailsVisible)
        {
            PopulateDesktops(desktops, windows);
        }
        Refresh(windows, selectedIndex);
    }

    public void ResetLayout(int selectedIndex)
    {
        _customBounds.Clear();
        _placementsDirty = true;
        SavePlacements();
        if (_page >= 0 && _windows.Count > 0)
        {
            _page = -1;
            SetSelection(selectedIndex);
        }
    }

    public int GetTabSelection(int selectedIndex, int direction)
    {
        if (_tabReturnIndex is { } returnIndex)
        {
            _tabReturnIndex = null;
            return returnIndex;
        }
        if (_windows.Count <= 1 || _tiles.Count == 0)
        {
            return selectedIndex;
        }

        var ordered = GetTilesInReadingOrder();
        var position = ordered.FindIndex(tile => tile.Index == selectedIndex);
        var next = position + direction;
        if (next >= 0 && next < ordered.Count)
        {
            return ordered[next].Index;
        }

        var pageCount = (_windows.Count + _perPage - 1) / _perPage;
        var nextPage = (_page + direction + pageCount) % pageCount;
        if (nextPage != _page)
        {
            ShowPage(nextPage);
            ordered = GetTilesInReadingOrder();
        }

        return (direction > 0 ? ordered[0] : ordered[^1]).Index;
    }

    internal int GetDirectionalSelection(int selectedIndex, int direction, bool vertical)
    {
        var position = _tiles.FindIndex(tile => tile.Index == selectedIndex);
        if (position < 0) return selectedIndex;

        Span<OverviewCardRect> bounds = stackalloc OverviewCardRect[_tiles.Count];
        for (var index = 0; index < _tiles.Count; index++)
        {
            var card = _tiles[index].Bounds;
            bounds[index] = new OverviewCardRect(card.X, card.Y, card.Width, card.Height);
        }

        return _tiles[OverviewCardLayout.FindDirectionalNeighbor(bounds, position, direction, vertical)].Index;
    }

    private List<PreviewTile> GetTilesInReadingOrder()
    {
        var byTop = _tiles.OrderBy(tile => tile.Bounds.Top).ToArray();
        var ordered = new List<PreviewTile>(byTop.Length);
        for (var start = 0; start < byTop.Length;)
        {
            var first = byTop[start].Bounds;
            var limit = first.Top + Math.Min(first.Height / 2, TabRowTolerance);
            var end = start + 1;
            while (end < byTop.Length && byTop[end].Bounds.Top <= limit)
            {
                end++;
            }

            ordered.AddRange(byTop[start..end]
                .OrderBy(tile => tile.Bounds.Left + tile.Bounds.Width / 2)
                .ThenBy(tile => tile.Index));
            start = end;
        }

        return ordered;
    }

    public void SetSelection(int selectedIndex)
    {
        if (HasDesktopSelection) SelectDesktopChoice(-1);
        _selectedIndex = selectedIndex;
        _selectionAnimating = true;
        _selectionAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var page = Math.Max(0, selectedIndex) / _perPage;
        if (_page != page)
        {
            ShowPage(page);
        }

        if (_tiles.FirstOrDefault(tile => tile.Index == selectedIndex) is { } selected)
        {
            RaisePreview(selected);
        }
        if (!_presenting || _themes.ReduceMotion)
        {
            UpdateSelection(snap: true);
        }
        else
        {
            UpdateSelection(snap: false);
            _motion.Start();
        }
    }

    private void ShowPage(int page)
    {
        _page = page;
        var animate = _presenting && !_themes.ReduceMotion;
        if (animate)
        {
            _cards.Opacity = 0;
            _previewOpacity = 0;
        }

        BuildPage();
        if (animate)
        {
            _pageAt = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    private void UpdateAnimation()
    {
        if (_revealFadeAt != 0)
        {
            var progress = _themes.ReduceMotion ? 1 : UiFrameLoop.Progress(_revealFadeAt, 110);
            var opacity = _revealFadeFrom * (1 - UiFrameLoop.Ease(progress));
            _overviewChrome.Opacity = _previewOpacity = opacity;
            RefreshThumbnailOpacity();
            if (progress >= 1) RemovePreviewsForReveal();
            return;
        }

        if (_revealAt != 0)
        {
            var progress = UiFrameLoop.Progress(_revealAt, 220);
            if (progress >= 1 || _themes.ReduceMotion || _canContinueReveal?.Invoke() == false)
            {
                EndWindowReveal();
                return;
            }

            var hole = OverviewRevealGeometry.GetCutout(_screen.Width, _screen.Height,
                _revealX, _revealY, 1 - Math.Pow(1 - progress, 3));
            var bounds = new PixelRect(hole.Left, hole.Top, hole.Right - hole.Left, hole.Bottom - hole.Top);
            if (bounds.Width > 0 && bounds.Height > 0 && bounds != _lastRevealHole)
            {
                if (!OverlayWindow.ApplyRevealCutout(_hwnd, _screen.Width, _screen.Height, bounds))
                {
                    EndWindowReveal();
                    return;
                }
                _revealRegionApplied = true;
                _lastRevealHole = bounds;
            }
            return;
        }
        if (_commitAt != 0)
        {
            var progress = _themes.ReduceMotion ? 1 : UiFrameLoop.Progress(_commitAt, 185);
            var opacity = _commitOpacity * (1 - UiFrameLoop.Ease(progress));
            ((UIElement)Content).Opacity = opacity;
            _previewOpacity = opacity;
            RefreshThumbnailOpacity();
            if (progress >= 1)
            {
                HideOverview();
                return;
            }
        }
        else if (_appearAt != 0 || _pageAt != 0)
        {
            var appearance = _themes.ReduceMotion || _appearAt == 0 ? 1 : UiFrameLoop.Ease(UiFrameLoop.Progress(_appearAt, 235));
            var page = _themes.ReduceMotion || _pageAt == 0 ? 1 : UiFrameLoop.Ease(UiFrameLoop.Progress(_pageAt, 155));
            _overviewChrome.Opacity = appearance;
            _cards.Opacity = page;
            _previewOpacity = appearance * page;
            RefreshThumbnailOpacity();

            _appearAt = appearance == 1 ? 0 : _appearAt;
            _pageAt = page == 1 ? 0 : _pageAt;
        }

        if (_selectionAnimating)
        {
            UpdateSelection(_themes.ReduceMotion);
        }
        if (_commitAt == 0 && _appearAt == 0 && _pageAt == 0 && !_selectionAnimating) _motion.Stop();
    }

    private void UpdateSelection(bool snap)
    {
        var progress = snap ? 1 : UiFrameLoop.Ease(UiFrameLoop.Progress(_selectionAt, 145));
        _selectionAnimating = false;
        foreach (var tile in _tiles)
        {
            var selected = !HasDesktopSelection && tile.Index == _selectedIndex;
            if (tile.IsSelected != selected || snap)
            {
                tile.IsSelected = selected;
                // Switch the whole color pair in one frame so the old card
                // never looks selected, and text stays readable throughout.
                UpdateTileHoverVisual(tile);
                tile.Marker.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                tile.Label.Foreground = selected ? _overviewSelectedInk : _overviewPrimary;
                tile.Grip.Foreground = selected ? _overviewSelectedInk : _overviewSecondary;
                tile.Label.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(tile.Label, selected ? "Выбрано" : "");
            }
            if (!selected) continue;
            tile.Marker.Opacity = 0.78 + 0.22 * progress;
            _selectionAnimating = progress < 1;
        }
    }

    internal void SetDesktopSwitchProgress(double progress)
    {
        _appearAt = 0;
        _pageAt = 0;
        _cards.Opacity = 1;
        _overviewChrome.Opacity = 1;
        var opacity = 1 - progress;
        ((UIElement)Content).Opacity = opacity;
        _previewOpacity = opacity;
        RefreshThumbnailOpacity();
    }

    internal void ShowDesktopSwitchFailure() =>
        _status.Text = "Не удалось переключить рабочий стол.";

    internal void ShowWindowCloseFailure() =>
        _status.Text = "Не удалось отправить запрос на закрытие окна.";

    internal async Task AnimateDesktopSwitchAsync(CancellationToken cancellation)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var from = 1 - ((UIElement)Content).Opacity;
        var motion = new UiFrameLoop(DispatcherQueue, () =>
        {
            var progress = UiFrameLoop.Progress(started, 230);
            SetDesktopSwitchProgress(from + (0.85 - from) * UiFrameLoop.Ease(progress));
            if (progress >= 1) completion.TrySetResult();
        });
        motion.Start();
        try { await completion.Task.WaitAsync(cancellation); }
        finally { motion.Stop(); }
    }

    internal void PrepareCommitHandoff()
    {
        if (!_presenting || _commitHandoff) return;

        _commitHandoff = true;
        SetTileHover(null);
        SetDesktopHover(null);
        ClearDropFeedback();
        _pointerTimer.Stop();
        _previewRetry.Stop();
        _actionPressed = null;
        _pressed = null;
        _desktopScroll.Visibility = Visibility.Collapsed;
        _taskDesktopZoomLoop?.Stop();
        _taskDesktopZooms.Clear();
        _taskDesktopTray.Visibility = Visibility.Collapsed;
        _taskDesktopHeader.Visibility = Visibility.Collapsed;
    }

    internal bool AcquireCommitFocus()
    {
        if (!_presenting || !_commitHandoff) return false;

        OverlayWindow.SetNonActivating(_hwnd, false);
        try
        {
            return OverlayWindow.ActivateForInput(_hwnd, focusTarget: false) && OverlayWindow.IsActiveWindow(_hwnd);
        }
        finally
        {
            if (!_persistentOverview) OverlayWindow.SetNonActivating(_hwnd, true);
        }
    }

    internal void BeginWindowRevealPreparation()
    {
        if (!_presenting || _themes.ReduceMotion) return;

        _appearAt = _pageAt = 0;
        _selectionAnimating = false;
        _revealFadeFrom = _previewOpacity;
        _cards.Opacity = 1;
        _overviewChrome.Opacity = _revealFadeFrom;
        _revealFadeAt = System.Diagnostics.Stopwatch.GetTimestamp();
        _motion.Start();
    }

    private void RemovePreviewsForReveal()
    {
        _revealFadeAt = 0;
        if (_revealPreviewsRemoved) return;
        _revealPreviewsRemoved = true;
        _overviewChrome.Opacity = _previewOpacity = 0;
        ClearTaskDesktopScenes();
        ClearThumbnails();
    }

    internal Task RevealSelectedWindowAsync(PixelRect origin, Func<bool> canContinue)
    {
        if (!_presenting || !_commitHandoff || _themes.ReduceMotion || !canContinue())
            return Task.CompletedTask;

        EndWindowReveal();
        RemovePreviewsForReveal();
        _revealX = origin.X + origin.Width / 2 - _screen.X;
        _revealY = origin.Y + origin.Height / 2 - _screen.Y;
        _canContinueReveal = canContinue;
        _revealAt = System.Diagnostics.Stopwatch.GetTimestamp();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _revealCompletion = completion;
        _motion.Start();
        return completion.Task;
    }

    private void EndWindowReveal()
    {
        _revealAt = _revealFadeAt = 0;
        _canContinueReveal = null;
        _lastRevealHole = null;
        _revealCompletion?.TrySetResult();
        _revealCompletion = null;
    }

    internal void BeginCommitTransition()
    {
        _appearAt = _pageAt = 0;
        _commitOpacity = ((UIElement)Content).Opacity;
        _commitAt = System.Diagnostics.Stopwatch.GetTimestamp();
        _motion.Start();
    }

    public void HideOverview(bool animate = false)
    {
        SetTileHover(null);
        SetDesktopHover(null);
        ClearDropFeedback();
        if (animate && _presenting && !_themes.ReduceMotion && ((UIElement)Content).Opacity > 0)
        {
            _pointerTimer.Stop();
            _previewRetry.Stop();
            BeginCommitTransition();
            return;
        }
        _presenting = false;
        EndWindowReveal();
        if (_persistentOverview)
        {
            _persistentOverview = false;
            OverlayWindow.SetNonActivating(_hwnd, true);
            if (Content is Grid root) root.IsTabStop = false;
        }
        _previewRetry.Stop();
        _motion.Stop();
        _commitAt = _appearAt = _pageAt = 0;
        _desktopConfirmation?.TrySetResult(false);
        _cards.Opacity = 1;
        SavePlacements();
        _pointerTimer.Stop();
        _pressed = null;
        _actionPressed = null;
        _dragging = _resizing = false;
        OverlayWindow.HideWithoutActivation(_hwnd);

        ClearTaskDesktopScenes();
        ClearThumbnails();
        _cards.Children.Clear();
        _tiles.Clear();
        _windows = [];
    }

    internal void WarmWallpaper() => UpdateWallpaper();

    private void UpdateWallpaper()
    {
        var path = _themes.HighContrast ? null : DesktopWallpaper.ReadWallpaperPath();
        if (string.Equals(path, _wallpaperPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _wallpaperPath = path;
        var version = ++_wallpaperLoadVersion;
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile && !uri.IsUnc)
            _ = LoadWallpaperAsync(uri.LocalPath, version);
        else
            _wallpaper.Source = null;
    }

    private async Task LoadWallpaperAsync(string path, int version)
    {
        try
        {
            var file = await global::Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoded = new BitmapImage { DecodePixelWidth = 2560 };
            await decoded.SetSourceAsync(stream);
            if (version == _wallpaperLoadVersion) _wallpaper.Source = decoded;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (version == _wallpaperLoadVersion) _wallpaper.Source = null;
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Overview: wallpaper could not be decoded. {exception}");
        }
    }

    private void UpdateOverviewPalette()
    {
        // Pick the actual local panel color before revealing the overview,
        // not an independent sample from the center of the underlying app.
        _attachedPanelPalette = GetAttachedBarPalette?.Invoke(_monitorId);
        if (_attachedPanelPalette is { } attached)
        {
            ApplyOverviewPalette(attached);
            return;
        }

        // If that monitor has no top bar, use the background under the overview.
        var sampleWidth = Math.Min(_screen.Width, Math.Max(1, Pixels(480)));
        var sampleHeight = Math.Min(_screen.Height, Math.Max(1, Pixels(120)));
        var luminance = _themes.HighContrast ? null : ScreenLuminance.Read(
            _screen.X + (_screen.Width - sampleWidth) / 2,
            _screen.Y + (_screen.Height - sampleHeight) / 3, sampleWidth, sampleHeight);
        var colors = _themes.GetDesktopStripColors(luminance);
        ApplyOverviewPalette(new(colors.Fill, colors.Primary, colors.Secondary, colors.Accent));
    }

    private void ApplyOverviewPalette(OverviewPanelPalette palette)
    {
        _overviewFill.Color = palette.Fill;
        _overviewHoverFill.Color = ToPlatform(OverviewContrast.ButtonState(ToCore(palette.Fill),
            ToCore(palette.Secondary), ToCore(palette.Accent), 0.18));
        if (_persistentOverview)
            SetTaskDesktopTrayPalette(palette.Fill, GetAttachedBarFill?.Invoke(_monitorId), _themes.HighContrast);
        var highContrast = _themes.HighContrast;
        var fill = ToCore(palette.Fill);
        var secondary = OverviewContrast.PanelCaptionText(fill, ToCore(palette.Secondary));
        _overviewPrimary.Color = ToPlatform(OverviewContrast.PanelCaptionText(fill, ToCore(palette.Primary)));
        _overviewSecondary.Color = ToPlatform(secondary);
        var accent = ToCore(palette.Accent);
        _overviewActionPressedFill.Color = ToPlatform(OverviewContrast.ButtonState(fill,
            ToCore(_overviewPrimary.Color), accent, 0.24));
        var light = fill.RelativeLuminance >= 0.30;
        _overviewBase.Color = GlazePalette.WithAlpha(palette.Fill, byte.MaxValue);
        _overviewShade.Color = GlazePalette.WithAlpha(palette.Fill, highContrast ? (byte)255 : light ? (byte)38 : (byte)85);
        var selection = OverviewContrast.SelectedCaption(fill, highContrast ? ToCore(palette.Primary) : accent);
        _overviewSelectedFill = ToPlatform(selection.Fill);
        _overviewSelectedInk.Color = ToPlatform(selection.Foreground);
        _overviewOutline.Color = highContrast ? palette.Primary : ToPlatform(OverviewContrast.Separator(fill, secondary));
        _overviewAccent.Color = ReadableOutline(palette.Accent, palette.Fill);
        _overviewOnAccent.Color = GlazePalette.OnAccent(_overviewAccent.Color);
        ((FrameworkElement)Content).RequestedTheme = highContrast ? ElementTheme.Default : light ? ElementTheme.Light : ElementTheme.Dark;
    }

    private void PopulateDesktops(IReadOnlyList<VirtualDesktopSlot> desktops, IReadOnlyList<SwitchableWindow> currentWindows)
    {
        var palette = _themes.GetDesktopStripColors();
        var windowsByDesktop = VirtualDesktopStrip.ReadWindows();
        if (_persistentOverview)
            _taskDesktopTray.Width = Math.Min(_width, 28 + TaskViewGeometry.AttachedTrayWidth(_width, TaskDesktopPreviewWidth, desktops.Count, Gap, Gap));
        if (_hoveredDrop is { EdgeDirection: 0 }) ResetDropHighlight();
        _desktopChoice = -1;
        SetDesktopHover(null);
        _desktopHoverCards.Clear();
        _desktopChoices.Clear();
        _desktopActions.Clear();
        _desktopDropTargets.Clear();
        _currentDesktopDropCard = null;
        ClearTaskDesktopScenes();
        _desktops.Children.Clear();
        foreach (var desktop in desktops)
        {
            var colors = new DesktopCardBrushes();
            var chrome = _persistentOverview ? _attachedPanelPalette : null;
            colors.Apply(chrome?.Fill ?? palette.Fill, chrome?.Primary ?? palette.Primary,
                chrome?.Secondary ?? palette.Secondary, chrome?.Accent ?? palette.Accent, _themes.HighContrast);
            var (fill, primary, secondary, accent) = (colors.Fill, colors.Primary, colors.Secondary, colors.Accent);
            var preview = new Grid { Background = fill, UseLayoutRounding = true };
            if (GetDesktopWallpaper(desktop) is { } wallpaper)
            {
                preview.Children.Add(new Image { Source = wallpaper, Stretch = Stretch.UniformToFill });
                if (!_persistentOverview && wallpaper is BitmapImage { UriSource.IsFile: true } image &&
                    image.UriSource.LocalPath is { } path &&
                    !string.Equals(path, _wallpaperPath, StringComparison.OrdinalIgnoreCase))
                    ReadDesktopCardColors(path, colors);
            }

            var windows = desktop.Id is { } deskId && (!desktop.IsCurrent || _persistentOverview)
                ? windowsByDesktop.GetValueOrDefault(deskId) : null;
            if (desktop.IsCurrent && windows is not { Count: > 0 })
            {
                windows = currentWindows.Select(window => new DesktopWindowInfo(window.Title, window.ExecutablePath,
                    _persistentOverview ? window.Handle : 0)).ToList();
            }
            if (windows is { Count: > 0 })
            {
                if (_persistentOverview) preview.Children.Add(BuildTaskDesktopScene(windows, colors));
                var icons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Spacing = 4,
                };
                foreach (var window in windows.Take(5))
                {
                    icons.Children.Add(CreateDesktopWindowIcon(window, foreground: secondary));
                }

                if (windows.Count > 5)
                {
                    icons.Children.Add(new TextBlock
                    {
                        Text = $"+{windows.Count - 5}",
                        Foreground = primary,
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 10,
                    });
                }

                preview.Children.Add(new Border
                {
                    Margin = new Thickness(4),
                    Padding = new Thickness(5, 3, 5, 3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(7),
                    Background = fill,
                    Child = icons,
                });
            }
            else
            {
                // Wallpaper can be bright and dark in the same image. Never put text directly on it.
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                label.Children.Add(new FontIcon { Glyph = "\uE7F4", FontSize = 11, Foreground = secondary });
                label.Children.Add(new TextBlock { Text = "Нет окон", FontSize = 11, Foreground = secondary });
                preview.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(7, 3, 7, 3),
                    CornerRadius = new CornerRadius(7),
                    Background = fill,
                    Child = label,
                });
            }
            var cardWidth = _persistentOverview ? TaskDesktopPreviewWidth : 160;
            var card = new StackPanel { Spacing = _persistentOverview ? 0 : 5 };
            var thumbnail = new Border
            {
                Height = _persistentOverview ? TaskDesktopPreviewHeight : 86,
                Background = fill,
                BorderBrush = primary,
                BorderThickness = new Thickness(_themes.HighContrast ? 1 : 0),
                CornerRadius = new CornerRadius(_persistentOverview ? 0 : 8),
                Child = preview,
            };
            var badge = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6),
                Padding = new Thickness(7, 3, 7, 3),
                CornerRadius = new CornerRadius(8),
                Background = accent,
                IsHitTestVisible = false,
                Visibility = desktop.IsCurrent && !_persistentOverview ? Visibility.Visible : Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = desktop.IsCurrent ? "✓ Текущий" : "↳ Перенести сюда",
                    Foreground = colors.OnAccent,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    FontSize = 11,
                },
            };
            if (!_persistentOverview) preview.Children.Add(badge);
            if (desktop.Id is { } id)
            {
                var open = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = thumbnail,
                };
                BindDesktopAction(open, "Перейти на " + desktop.Name, () =>
                {
                    if (!desktop.IsCurrent) DesktopSwitchRequested?.Invoke(id);
                });
                if (!desktop.IsCurrent) _desktopDropTargets[id] = (card, badge);
                var actions = new Grid();
                actions.Children.Add(open);
                if (!_persistentOverview && desktop.CanEdit && desktops.Count > 1)
                {
                    var remove = CreateDesktopAction(
                        "Удалить " + desktop.Name, () => EditDesktopRequested?.Invoke(desktop, true), secondary, "\uE711");
                    remove.Margin = new Thickness(0, 4, 4, 0);
                    remove.HorizontalAlignment = HorizontalAlignment.Right;
                    remove.VerticalAlignment = VerticalAlignment.Top;
                    remove.Background = fill;
                    StyleDesktopAction(remove, colors);
                    actions.Children.Add(remove);
                }

                card.Children.Add(actions);
            }
            else
            {
                card.Children.Add(thumbnail);
            }

            var captionFill = desktop.IsCurrent ? colors.Selected : fill;
            var name = new TextBlock
            {
                Text = _persistentOverview && desktop.IsCurrent ? "✓  " + desktop.Name : desktop.Name,
                FontWeight = desktop.IsCurrent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = primary,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            UIElement captionContent;
            if (desktop.CanEdit && desktop.Id is { } editableId)
            {
                var caption = new Grid { ColumnSpacing = 3 };
                var actionWidth = _persistentOverview && desktops.Count > 1 ? new GridLength(52) : GridLength.Auto;
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = actionWidth });
                caption.ColumnDefinitions.Add(new ColumnDefinition());
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = actionWidth });
                var addLeft = CreateDesktopAction("Добавить рабочий стол слева", () => InsertDesktop(editableId, false), secondary);
                addLeft.HorizontalAlignment = HorizontalAlignment.Left;
                StyleDesktopAction(addLeft, colors);
                caption.Children.Add(addLeft);
                var rename = new Button
                {
                    Padding = new Thickness(3, 1, 3, 1),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = name,
                };
                BindDesktopAction(rename, "Переименовать " + desktop.Name, () => EditDesktopRequested?.Invoke(desktop, false));
                StyleDesktopAction(rename, colors);
                Grid.SetColumn(rename, 1);
                caption.Children.Add(rename);
                var addRight = CreateDesktopAction("Добавить рабочий стол справа", () => InsertDesktop(editableId, true), secondary);
                StyleDesktopAction(addRight, colors);
                FrameworkElement right = addRight;
                if (_persistentOverview && desktops.Count > 1)
                {
                    var remove = CreateDesktopAction("Удалить " + desktop.Name,
                        () => EditDesktopRequested?.Invoke(desktop, true), secondary, "\uE711");
                    StyleDesktopAction(remove, colors);
                    var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
                    actions.Children.Add(addRight);
                    actions.Children.Add(remove);
                    right = actions;
                }
                right.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(right, 2);
                caption.Children.Add(right);
                captionContent = caption;
            }
            else
            {
                captionContent = name;
            }

            var captionBorder = new Border
            {
                Background = captionFill,
                CornerRadius = new CornerRadius(_persistentOverview ? 0 : 12),
                Padding = desktop.CanEdit && desktop.Id is not null ? new Thickness(0) : new Thickness(5, 3, 5, 3),
                Child = captionContent,
            };
            if (_persistentOverview)
            {
                captionBorder.Height = TaskDesktopCaptionHeight;
                badge.HorizontalAlignment = HorizontalAlignment.Center;
                badge.VerticalAlignment = VerticalAlignment.Center;
                badge.Margin = new Thickness(0);
                var captionSurface = new Grid();
                captionSurface.Children.Add(captionBorder);
                captionSurface.Children.Add(badge);
                card.Children.Add(captionSurface);
            }
            else card.Children.Add(captionBorder);

            if (desktop.IsCurrent) _currentDesktopDropCard = card;
            if (_persistentOverview)
            {
                var frame = new Border
                {
                    Width = cardWidth,
                    VerticalAlignment = VerticalAlignment.Top,
                    CornerRadius = new CornerRadius(12),
                    BorderThickness = new Thickness(1),
                    BorderBrush = desktop.IsCurrent ? accent : _themes.HighContrast ? colors.Outline :
                        new SolidColorBrush(GlazePalette.WithAlpha(secondary.Color, 68)),
                    UseLayoutRounding = true,
                    Child = card,
                };
                ClipTaskDesktopCard(card);
                _desktopHoverCards.Add(new(frame, captionBorder, captionFill, colors.Hover,
                    frame, frame.BorderBrush, colors.Accent));
                if (desktop.IsCurrent)
                {
                    frame.RenderTransformOrigin = new Point(0.5, 0);
                    frame.RenderTransform = new CompositeTransform { ScaleX = 1.035, ScaleY = 1.035 };
                    frame.Loaded += (_, _) =>
                    {
                        if (_currentDesktopDropCard == card)
                            frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                    };
                }
                if (!desktop.IsCurrent && desktop.Id is { } choiceId)
                    _desktopChoices.Add((choiceId, frame, frame.BorderBrush));
                _desktops.Children.Add(frame);
            }
            else
            {
                card.Width = cardWidth;
                _desktopHoverCards.Add(new(card, captionBorder, captionFill, colors.Hover,
                    null, null, colors.Accent));
                _desktops.Children.Add(card);
            }
        }
    }

    private void ReadDesktopCardColors(string path, DesktopCardBrushes brushes)
    {
        var key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
        if (!_desktopLightSamples.TryGetValue(key, out var request))
        {
            if (_desktopLightSamples.Count >= 32) _desktopLightSamples.Clear();
            request = Task.Run(() => SampleWallpaper(path));
            _desktopLightSamples.Add(key, request);
        }
        _ = ApplyDesktopCardColorsAsync(request, brushes);
    }

    private async Task ApplyDesktopCardColorsAsync(Task<double?> request, DesktopCardBrushes brushes)
    {
        if (await request.ConfigureAwait(false) is not { } luminance) return;
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_themes.HighContrast) return;
            var palette = _themes.GetDesktopStripColors(luminance);
            brushes.Apply(palette.Fill, palette.Primary, palette.Secondary, palette.Accent, _themes.HighContrast);
        });
    }

    private static double? SampleWallpaper(string path)
    {
        try
        {
            if (ShellIconProvider.TryGetThumbnail(path, 16) is not { Bgra.Length: >= 4 } pixels) return null;
            var total = 0.0;
            var count = 0;
            for (var index = 0; index + 3 < pixels.Bgra.Length; index += 4)
            {
                total += new GlazeColor(pixels.Bgra[index + 2], pixels.Bgra[index + 1], pixels.Bgra[index]).RelativeLuminance;
                count++;
            }
            return count == 0 ? null : total / count;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            return null;
        }
    }

    private static void StyleDesktopAction(Button button, DesktopCardBrushes colors)
    {
        button.Foreground = colors.Primary;
        button.Resources["ButtonForegroundPointerOver"] = colors.Primary;
        button.Resources["ButtonForegroundPressed"] = colors.Primary;
        button.Resources["ButtonBackgroundPointerOver"] = colors.Hover;
        button.Resources["ButtonBackgroundPressed"] = colors.Pressed;
    }

    private static GlazeColor ToCore(global::Windows.UI.Color color) => new(color.R, color.G, color.B, color.A);

    private static global::Windows.UI.Color ToPlatform(GlazeColor color) =>
        global::Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B);

    private static global::Windows.UI.Color ReadableOutline(global::Windows.UI.Color color, global::Windows.UI.Color fill) =>
        ToPlatform(OverviewContrast.Outline(ToCore(color), ToCore(fill)));

    private sealed class DesktopCardBrushes
    {
        public SolidColorBrush Fill { get; } = new();
        public SolidColorBrush Primary { get; } = new();
        public SolidColorBrush Secondary { get; } = new();
        public SolidColorBrush Selected { get; } = new();
        public SolidColorBrush Outline { get; } = new();
        public SolidColorBrush Accent { get; } = new();
        public SolidColorBrush OnAccent { get; } = new();
        public SolidColorBrush Hover { get; } = new();
        public SolidColorBrush Pressed { get; } = new();

        public void Apply(global::Windows.UI.Color fill, global::Windows.UI.Color primary, global::Windows.UI.Color secondary,
            global::Windows.UI.Color accent, bool highContrast)
        {
            Fill.Color = fill;
            Primary.Color = primary;
            Secondary.Color = secondary;
            Outline.Color = highContrast ? primary : ToPlatform(OverviewContrast.Separator(ToCore(fill), ToCore(secondary)));
            Selected.Color = highContrast ? fill : ToPlatform(OverviewContrast.ButtonState(ToCore(fill), ToCore(secondary), ToCore(accent), 0.24));
            Accent.Color = ReadableOutline(accent, fill);
            OnAccent.Color = GlazePalette.OnAccent(Accent.Color);
            Hover.Color = ToPlatform(OverviewContrast.ButtonState(ToCore(fill), ToCore(secondary), ToCore(accent), 0.12));
            Pressed.Color = ToPlatform(OverviewContrast.ButtonState(ToCore(fill), ToCore(secondary), ToCore(accent), 0.24));
        }
    }

    private ImageSource? GetDesktopWallpaper(VirtualDesktopSlot desktop)
    {
        if (_themes.HighContrast)
        {
            return null;
        }

        if (desktop.WallpaperPath is not { Length: > 0 } path ||
            !Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile || !File.Exists(path))
        {
            return _wallpaper.Source;
        }

        var width = _persistentOverview ? TaskDesktopPreviewWidth * 1.06 : 160;
        var decodeWidth = Math.Clamp((int)Math.Ceiling(width * _scale * 1.25 / 120) * 120, 360, 1440);
        if (!_desktopWallpapers.TryGetValue(path, out var image) || image.DecodePixelWidth < decodeWidth)
        {
            if (_desktopWallpapers.Count >= 32)
            {
                _desktopWallpapers.Clear();
            }

            image = new BitmapImage { DecodePixelWidth = decodeWidth, UriSource = uri };
            _desktopWallpapers[path] = image;
        }

        return image;
    }

    private Grid CreateDesktopWindowIcon(DesktopWindowInfo window, double size = 17, Brush? foreground = null)
    {
        var glyph = new FontIcon
        {
            Glyph = "\uE737",
            FontSize = size - 3,
            Foreground = foreground ?? _overviewSecondary,
        };
        var content = new Grid { Width = size, Height = size };
        content.Children.Add(glyph);
        ToolTipService.SetToolTip(content, window.Title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(content, window.Title);
        if (window.ExecutablePath is { Length: > 0 } path)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            content.Children.Add(image);
            var sizePixels = size * _scale <= 48 ? 48 : size * _scale <= 64 ? 64 : 96;
            var cacheKey = $"{sizePixels}:{path}";
            if (!_desktopIconRequests.TryGetValue(cacheKey, out var request))
            {
                if (_desktopIconRequests.Count >= 128)
                {
                    _desktopIconRequests.Clear();
                }

                request = Task.Run(() => ShellIconProvider.TryReadExecutableIcon(path, sizePixels)
                    ?? ShellIconProvider.TryGetIcon(path, sizePixels));
                _desktopIconRequests.Add(cacheKey, request);
            }

            _ = ApplyDesktopIconAsync(request, image, glyph, sizePixels);
        }

        return content;
    }

    private async Task ApplyDesktopIconAsync(Task<IconPixels?> request, Image image, FontIcon glyph, int sizePixels)
    {
        try
        {
            var pixels = await request.ConfigureAwait(false);
            if (pixels is not null)
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (IconBitmap.Create(pixels, sizePixels) is { } icon)
                    {
                        image.Source = icon;
                        glyph.Visibility = Visibility.Collapsed;
                    }
                });
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Could not load a desktop window icon.");
        }
    }

    private Button CreateDesktopAction(string label, Action action, Brush foreground, string glyph = "\uE710")
    {
        var button = CreateOverviewAction(foreground, glyph);
        BindDesktopAction(button, label, action);
        return button;
    }

    private static Button CreateOverviewAction(Brush foreground, string glyph)
    {
        return new Button
        {
            Width = 25,
            Height = 24,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 11,
                Foreground = foreground,
            },
        };
    }

    private void BindDesktopAction(Button button, string label, Action action)
    {
        BindOverviewAction(button, label, action);
        _desktopActions.Add((button, action));
    }

    private void BindOverviewAction(Button button, string label, Action action)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.IsTabStop = false;
        button.AllowFocusOnInteraction = false;
        button.Click += (_, _) => InvokeOverviewAction(button, action);
    }

    private void InvokeOverviewAction(Button button, Action action)
    {
        var now = Environment.TickCount64;
        if (button == _lastAction && now - _lastActionAt < 250)
        {
            return;
        }

        _lastAction = button;
        _lastActionAt = now;
        action();
    }

    private void InsertDesktop(Guid desktop, bool after)
    {
        var inserted = VirtualDesktopStrip.TryInsert(desktop, after);
        PopulateDesktops(VirtualDesktopStrip.Read(), _windows);
        if (inserted)
        {
            DesktopListChanged?.Invoke();
        }
        else
        {
            _status.Text = "Не удалось добавить рабочий стол в выбранное место.";
        }
    }

    public async Task EditDesktopAsync(VirtualDesktopSlot desktop, bool remove)
    {
        _pointerTimer.Stop();
        ((UIElement)Content).Opacity = 1;
        _overviewChrome.Opacity = 1;
        _desktopScroll.IsEnabled = false;
        _editingDesktop = true;
        foreach (var tile in _tiles)
        {
            UpdateThumbnail(tile);
        }
        OverlayWindow.SetNonActivating(_hwnd, false);
        try
        {
            Activate();
            _ = OverlayWindow.ActivateForInput(_hwnd);
            if (remove)
            {
                await ConfirmRemoveDesktopAsync(desktop);
                return;
            }

            var input = new TextBox { Text = desktop.Name, MaxLength = 128, Header = "Новое имя", Foreground = _overviewPrimary };
            var dialog = new ContentDialog
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
                Title = "Переименовать рабочий стол",
                RequestedTheme = _themes.HighContrast ? ElementTheme.Default : ToCore(_overviewFill.Color).RelativeLuminance >= 0.3 ? ElementTheme.Light : ElementTheme.Dark,
                Background = _overviewFill,
                Foreground = _overviewPrimary,
                PrimaryButtonText = "Сохранить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                Content = input,
            };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = _overviewPrimary };
            var fields = new StackPanel { Spacing = 8 };
            fields.Children.Add(input);
            fields.Children.Add(error);
            dialog.Content = fields;
            dialog.Opened += (_, _) =>
            {
                _ = input.Focus(FocusState.Programmatic);
                input.SelectAll();
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (desktop.Id is not { } id || !VirtualDesktopStrip.TryRename(id, input.Text))
                {
                    args.Cancel = true;
                    error.Text = string.IsNullOrWhiteSpace(input.Text)
                        ? "Введите имя рабочего стола."
                        : "Windows не удалось переименовать рабочий стол.";
                }
            };
            ThemeApplicator.PrepareGlazeDialog(dialog, (FrameworkElement)Content);
            _ = await dialog.ShowAsync();
        }
        finally
        {
            _editingDesktop = false;
            _desktopScroll.IsEnabled = true;
            OverlayWindow.SetNonActivating(_hwnd, !_persistentOverview);
            if (_persistentOverview && _presenting)
            {
                _leftDown = OverlayWindow.IsLeftButtonDown();
                _pointerTimer.Start();
                if (Content is Grid root) _ = root.Focus(FocusState.Programmatic);
            }
            RefreshPreviewLayers();
        }
    }

    private async Task ConfirmRemoveDesktopAsync(VirtualDesktopSlot desktop)
    {
        var root = (Grid)Content;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _desktopConfirmation = completion;
        var title = new TextBlock
        {
            Text = "Удалить рабочий стол?",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = _overviewPrimary,
        };
        var message = new TextBlock
        {
            Text = $"«{desktop.Name}» будет закрыт. Открытые окна перейдут на соседний стол.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = _overviewSecondary,
        };
        var cancel = new Button { Content = "Отмена", Background = _overviewFill, Foreground = _overviewPrimary, BorderBrush = _overviewOutline };
        var confirm = new Button
        {
            Content = "Удалить стол",
            Background = _overviewAccent,
            Foreground = _overviewOnAccent,
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(title);
        fields.Children.Add(message);
        var windows = desktop.IsCurrent
            ? _windows.Select(window => new DesktopWindowInfo(window.Title, window.ExecutablePath, window.Handle)).ToList()
            : desktop.Id is { } deskId ? VirtualDesktopStrip.ReadWindows().GetValueOrDefault(deskId) : null;
        var previewTiles = new List<(Border Surface, long Handle)>();
        if (windows is { Count: > 0 })
        {
            var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var window in windows.Take(3))
            {
                var surface = new Border
                {
                    Width = 110,
                    Height = 58,
                    CornerRadius = new CornerRadius(7),
                    Background = _overviewFill,
                    BorderBrush = _overviewOutline,
                    BorderThickness = new Thickness(1),
                    Child = CreateDesktopWindowIcon(window, foreground: _overviewSecondary),
                };
                var card = new StackPanel { Width = 110, Spacing = 3 };
                card.Children.Add(surface);
                card.Children.Add(new TextBlock
                {
                    Text = window.Title,
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = _overviewSecondary,
                });
                previewRow.Children.Add(card);
                previewTiles.Add((surface, window.WindowHandle));
            }

            fields.Children.Add(new ScrollViewer
            {
                Content = previewRow,
                HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }
        fields.Children.Add(buttons);


        var sheet = new Border
        {
            Width = Math.Min(440, _width - 2 * Gap),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gap),
            Padding = new Thickness(18),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = _overviewOutline,
            Background = _overviewFill,
            Child = fields,
        };
        var overlay = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(72, 18, 18, 22)),
        };
        overlay.Children.Add(sheet);
        Grid.SetRowSpan(overlay, 2);
        root.Children.Add(overlay);

        cancel.Click += (_, _) => completion.TrySetResult(false);
        confirm.Click += (_, _) =>
        {
            if (desktop.Id is { } id && VirtualDesktopStrip.TryRemove(id))
            {
                completion.TrySetResult(true);
            }
            else
            {
                message.Text = "Не удалось удалить этот стол. Возможно, он остался последним.";
            }
        };
        overlay.KeyDown += (_, args) =>
        {
            if (args.Key == global::Windows.System.VirtualKey.Escape)
            {
                args.Handled = true;
                completion.TrySetResult(false);
            }
        };
        var thumbnails = new List<DesktopThumbnail>();
        overlay.Loaded += (_, _) =>
        {
            _ = cancel.Focus(FocusState.Programmatic);
            var dialog = sheet.TransformToVisual(root).TransformBounds(new Rect(0, 0, sheet.ActualWidth, sheet.ActualHeight));
            _desktopDialogBounds = new PixelRect(Pixels(dialog.X), Pixels(dialog.Y), Pixels(dialog.Width), Pixels(dialog.Height));
            RefreshPreviewLayers();
            foreach (var (surface, window) in previewTiles)
            {
                if (window == 0)
                {
                    continue;
                }

                var bounds = surface.TransformToVisual(root).TransformBounds(
                    new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
                if (DesktopThumbnail.TryCreate(_hwnd, (nint)window, Pixels(bounds.X), Pixels(bounds.Y),
                    Pixels(bounds.Width), Pixels(bounds.Height)) is { } thumbnail)
                {
                    thumbnails.Add(thumbnail);
                }
            }
        };

        try
        {
            _ = await completion.Task;
        }
        finally
        {
            foreach (var thumbnail in thumbnails)
            {
                thumbnail.Dispose();
            }

            root.Children.Remove(overlay);
            _desktopDialogBounds = null;
            _desktopConfirmation = null;
        }
    }

    private (Button? Button, Action? Invoke) FindDesktopAction(double x, double y)
    {
        if (!_desktopDetailsVisible || x < Gap || x >= _width - Gap || y < Gap || y >= CardTop)
        {
            return default;
        }

        var point = new Point(x, y);
        for (var i = _desktopActions.Count - 1; i >= 0; i--)
        {
            var (button, action) = _desktopActions[i];
            var bounds = button.TransformToVisual((UIElement)Content)
                .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            if (bounds.Contains(point))
            {
                return (button, action);
            }
        }

        return default;
    }

    private (Button? Button, Action? Invoke) FindOverviewAction(double x, double y)
    {
        if (_editingDesktop) return default;
        if (y < CardTop) return FindDesktopAction(x, y);

        var point = new Point(x, y - CardTop);
        if (HitTile(point) is not { } tile || TopBarObstacles().Any(rect => rect.Contains(point)))
            return default;

        var button = tile.CloseButton;
        var bounds = button.TransformToVisual((UIElement)Content)
            .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
        return bounds.Contains(new Point(x, y)) ? (button, tile.CloseAction) : default;
    }

    private void BuildPage()
    {
        SetTileHover(null);
        ClearDropFeedback();
        ClearThumbnails();
        _cards.Children.Clear();
        _tiles.Clear();
        _pressed = null;
        var first = _page * _perPage;
        var count = Math.Min(_perPage, _windows.Count - first);
        _status.Text = count == 0 ? "Нет открытых окон" :
            _windows.Count > _perPage ? $"Страница {_page + 1} из {(_windows.Count + _perPage - 1) / _perPage}" : "";
        if (count <= 0)
        {
            return;
        }

        var area = new OverviewCardRect(0, _overviewHeaderSpace, _width,
            Math.Max(1, AutomaticHeight - _overviewHeaderSpace));
        var aspects = _windows.Skip(first).Take(count).Select(window => window.PreviewAspectRatio).ToArray();
        var usageScales = OverviewCardLayout.UsageScales(_windows.Select(window => window.RecentActivationCount).ToArray());
        var layout = OverviewCardLayout.Create(aspects, Columns, area, CardGap, TitleHeight,
            usageScales.AsSpan(first, count).ToArray(), MaxCardGap);

        for (var i = 0; i < layout.Length; i++)
        {
            var window = _windows[first + i];
            if (_customBounds.TryGetValue((_monitorId, window.Handle, window.ProcessId), out var saved))
            {
                _ = OverviewCardLayout.TryKeepPlacement(layout, i, area,
                    new OverviewCardRect(saved.X, saved.Y, saved.Width, saved.Height), CardGap / 3);
            }
        }

        for (var i = 0; i < layout.Length; i++)
        {
            var bounds = layout[i];
            AddCard(first + i, new Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        }

        RefreshPreviewLayers();
    }

    private void AddCard(int index, Rect bounds)
    {
        var window = _windows[index];
        var label = new TextBlock
        {
            Text = window.IsMinimized ? $"{window.Title} · свёрнуто" : window.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(26, 0, ResizeGripSize + 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _overviewPrimary,
            FontSize = 13,
        };
        ToolTipService.SetToolTip(label, label.Text);
        var marker = new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 12,
            Margin = new Thickness(9, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = _overviewSelectedInk,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        var captionFill = new SolidColorBrush(_overviewFill.Color);
        var caption = new Grid
        {
            Background = captionFill,
            Height = TitleHeight,
            VerticalAlignment = VerticalAlignment.Bottom,
            CornerRadius = new CornerRadius(0, 0, 11, 11),
        };
        caption.Children.Add(label);
        caption.Children.Add(marker);
        var content = new Grid();
        var previewFrame = new Border
        {
            Margin = new Thickness(3, 3, 3, TitleHeight + 3),
            CornerRadius = new CornerRadius(8),
            Background = _overviewFill,
            IsHitTestVisible = false,
        };
        content.Children.Add(previewFrame);
        var card = new Border
        {
            Width = bounds.Width,
            Height = bounds.Height,
            Background = _overviewFill,
            BorderThickness = new Thickness(_themes.HighContrast ? 1 : 0),
            BorderBrush = _overviewOutline,
            CornerRadius = new CornerRadius(11),
            Child = content,
        };
        var grip = new TextBlock
        {
            Text = "◢",
            FontSize = 14,
            Foreground = _overviewSecondary,
            Width = ResizeGripSize,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3),
        };
        ToolTipService.SetToolTip(grip, "Изменить размер. Перетащите угол или нажмите + / −");
        caption.Children.Add(grip);
        var closeGlyph = new GeometryGroup();
        closeGlyph.Children.Add(new LineGeometry { StartPoint = new Point(1.5, 1.5), EndPoint = new Point(8.5, 8.5) });
        closeGlyph.Children.Add(new LineGeometry { StartPoint = new Point(8.5, 1.5), EndPoint = new Point(1.5, 8.5) });
        var closeButton = new Button
        {
            Width = CloseButtonSize,
            Height = CloseButtonSize,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            Margin = new Thickness(0, CloseButtonInset, CloseButtonInset, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(_themes.HighContrast ? 2 : 1),
            BorderBrush = _overviewOutline,
            Background = _overviewBase,
            Content = new Microsoft.UI.Xaml.Shapes.Path
            {
                Width = 10,
                Height = 10,
                Data = closeGlyph,
                Stroke = _overviewPrimary,
                StrokeThickness = 1.5,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            },
        };
        closeButton.Resources["ButtonBackgroundPointerOver"] = _overviewHoverFill;
        closeButton.Resources["ButtonBorderBrushPointerOver"] = _overviewOutline;
        closeButton.Resources["ButtonBackgroundPressed"] = _overviewActionPressedFill;
        closeButton.Resources["ButtonBorderBrushPressed"] = _overviewOutline;
        Action close = () => ItemCloseRequested?.Invoke(window);
        BindOverviewAction(closeButton, "Закрыть окно (Q или Delete)", close);
        content.Children.Add(caption);

        var image = new Image
        {
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
        };
        content.Children.Insert(1, image);
        var hoverOutline = new Border
        {
            BorderBrush = _themes.HighContrast ? _overviewPrimary : _overviewAccent,
            BorderThickness = new Thickness(_themes.HighContrast ? 2 : 1),
            CornerRadius = new CornerRadius(11),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        content.Children.Add(hoverOutline);
        content.Children.Add(closeButton);
        var tile = new PreviewTile(index, window.Handle, card, bounds, image, window.PreviewAspectRatio,
            captionFill, marker, label, grip, hoverOutline, closeButton, close);
        tile.ZIndex = _previewOrder.GetValueOrDefault((window.Handle, window.ProcessId));
        Canvas.SetZIndex(card, tile.ZIndex);
        _tiles.Add(tile);
        _cards.Children.Add(card);
        ApplyTileBounds(tile, bounds);
    }

    private void UpdateTileHoverVisual(PreviewTile tile)
    {
        var hovered = ReferenceEquals(tile, _pointedTile) && !tile.IsSelected;
        tile.CaptionFill.Color = tile.IsSelected ? _overviewSelectedFill :
            hovered ? _overviewHoverFill.Color : _overviewFill.Color;
        tile.HoverOutline.Visibility = hovered ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetTileHover(PreviewTile? tile)
    {
        if (ReferenceEquals(_pointedTile, tile)) return;
        var previous = _pointedTile;
        _pointedTile = tile;
        if (previous is not null) UpdateTileHoverVisual(previous);
        if (tile is not null) UpdateTileHoverVisual(tile);
    }

    private void SetDesktopHover(DesktopHoverCard? card)
    {
        if (ReferenceEquals(_pointedDesktop, card)) return;
        var previous = _pointedDesktop;
        _pointedDesktop = card;

        void Repaint(DesktopHoverCard item, bool hovered)
        {
            item.Caption.Background = hovered ? item.HoverFill : item.RestFill;
            if (item.Frame is { } frame && (!HasDesktopSelection || _desktopChoices[_desktopChoice].Frame != frame))
                frame.BorderBrush = hovered ? item.HoverOutline : item.RestOutline;
        }

        if (previous is not null) Repaint(previous, false);
        if (card is not null) Repaint(card, true);
    }

    private void UpdatePointerHighlight(double x, double y, bool pointerBusy)
    {
        if (pointerBusy || _editingDesktop || IsPointerOverDockPreview?.Invoke() == true)
        {
            SetTileHover(null);
            SetDesktopHover(null);
            return;
        }

        var cursor = new Point(x, y);
        var desktop = _desktopDetailsVisible && x >= Gap && x < _width - Gap && y >= Gap && y < CardTop
            ? _desktopHoverCards.LastOrDefault(card => DesktopDropBounds(card.HitArea).Contains(cursor)) : null;
        SetDesktopHover(desktop);
        var tilePoint = new Point(x, y - CardTop);
        var tile = desktop is null ? HitTile(tilePoint) : null;
        SetTileHover(tile is not null && !TopBarObstacles().Any(rect => rect.Contains(tilePoint)) ? tile : null);
    }

    private void OnPointerTick(DispatcherQueueTimer sender, object args)
    {
        if (_commitHandoff) return;

        var down = OverlayWindow.IsLeftButtonDown();
        var wasDown = _leftDown;
        _leftDown = down;
        // The Dock owns new clicks on its popover while Alt+Tab is open.
        // Never steal a release from an already-started overview drag.
        if (down && !wasDown && IsPointerOverDockPreview?.Invoke() == true)
        {
            SetTileHover(null);
            SetDesktopHover(null);
            return;
        }
        if (!OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y))
        {
            SetTileHover(null);
            SetDesktopHover(null);
            if (!down)
            {
                if (_pressed is not null)
                {
                    _pressed = null;
                    ClearDropFeedback();
                    SavePlacements();
                    PreviewInteractionCompleted?.Invoke();
                }
            }

            return;
        }

        var clientX = x / _scale;
        var clientY = y / _scale;
        UpdatePointerHighlight(clientX, clientY, down || _pressed is not null);
        if (down != wasDown)
        {
            var (button, action) = FindOverviewAction(clientX, clientY);
            if (down && HasDesktopSelection) SelectDesktopChoice(-1);
            if (down)
            {
                _actionPressed = button;
                if (button is not null) return;
            }
            else if (_actionPressed is { } pressedButton)
            {
                _actionPressed = null;
                if (button == pressedButton && action is not null)
                {
                    InvokeOverviewAction(button, action);
                }

                return;
            }
        }
        var point = new Point(clientX, clientY - CardTop);
        if (down && !wasDown)
        {
            _pressed = TopBarObstacles().Any(rect => rect.Contains(point)) ? null : HitTile(point);
            _pressPoint = point;
            _dragging = false;
            if (_pressed is { } pressed)
            {
                KeepPanelsAbove?.Invoke(_hwnd);
                _pressBounds = pressed.Bounds;
                _resizing = point.X >= _pressBounds.Right - ResizeGripSize && point.Y >= _pressBounds.Bottom - ResizeGripSize;
            }

            return;
        }

        if (_pressed is not { } tile)
        {
            return;
        }

        if (down)
        {
            KeepPanelsAbove?.Invoke(_hwnd);
            var dx = point.X - _pressPoint.X;
            var dy = point.Y - _pressPoint.Y;
            if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < 6)
            {
                return;
            }

            if (!_dragging)
            {
                _dragging = true;
                if (!_resizing && CanMovePreviewToDesktop?.Invoke() == true)
                {
                    _dropDesktops = VirtualDesktopStrip.Read();
                    _dropHintBackup = _status.Text;
                    _status.Text = "Перетащи окно под карточку стола или к краю экрана";
                }
                RaisePreview(tile);
            }
            var bounds = _resizing
                ? ConstrainResize(tile, _pressBounds, _pressBounds.Width + dx, _pressBounds.Height + dy)
                : ConstrainMove(new Rect(_pressBounds.X + dx, _pressBounds.Y + dy,
                    _pressBounds.Width, _pressBounds.Height), tile.Bounds);
            if (!_resizing && _dropHintBackup is not null)
                UpdateDropFeedback(FindDesktopDrop(x, y));
            if (bounds == tile.Bounds)
            {
                return;
            }
            if (_resizing) ApplyResize(tile, bounds);
            else
            {
                ApplyTileBounds(tile, bounds);
                RefreshPreviewLayers();
            }
            return;
        }

        _pressed = null;
        if (_dragging)
        {
            if (_resizing)
                ApplyResize(tile, ConstrainResize(tile, _pressBounds,
                    _pressBounds.Width + point.X - _pressPoint.X, _pressBounds.Height + point.Y - _pressPoint.Y));
            var target = _resizing || _dropHintBackup is null ? null : FindDesktopDrop(x, y);
            var armed = target is { } hit && CanCommitDesktopDrop(hit);
            ClearDropFeedback();
            if (armed && target is { Target: var drop })
            {
                if (MovePreviewToDesktop?.Invoke(tile.Index, drop) != true)
                {
                    ApplyTileBounds(tile, _pressBounds);
                    RefreshPreviewLayers();

                    _status.Text = "Не удалось подтвердить перенос окна.";
                }
                PreviewInteractionCompleted?.Invoke();
                return;
            }
            _customBounds[(_monitorId, tile.Handle, _windows[tile.Index].ProcessId)] = tile.Bounds;
            _placementsDirty = true;
            SavePlacements();
        }
        else if (wasDown && tile == HitTile(point))
        {
            ItemActivated?.Invoke(tile.Index);
        }
        PreviewInteractionCompleted?.Invoke();
    }

    private readonly record struct DropHit(OverviewDesktopDrop Target, bool Soft);

    private DropHit? FindDesktopDrop(int x, int y)
    {
        if (CanMovePreviewToDesktop?.Invoke() != true || x < 0 || y < 0 || x >= _screen.Width || y >= _screen.Height)
            return null;

        var point = new Point(x / _scale, y / _scale);
        var deltaX = point.X - _pressPoint.X;
        var deltaY = point.Y - CardTop - _pressPoint.Y;
        var approachesStrip = deltaY <= -12;

        if (_desktopDetailsVisible && point.Y <= CardTop + OverviewDropTargeting.ReachBelowCard &&
            point.X >= Gap && point.X < _width - Gap)
        {
            if (_currentDesktopDropCard is { } current)
            {
                var currentBounds = DesktopDropBounds(current);
                if (currentBounds.Contains(point) ||
                    OverviewDropTargeting.IsBelowCard(point.X, point.Y, currentBounds.Left, currentBounds.Right, currentBounds.Bottom))
                    return null;
            }

            DropHit? soft = null;
            foreach (var (id, (card, _)) in _desktopDropTargets)
            {
                var bounds = DesktopDropBounds(card);
                if (bounds.Contains(point)) return new(new OverviewDesktopDrop(id), Soft: false);
                if (approachesStrip && OverviewDropTargeting.IsBelowCard(point.X, point.Y, bounds.Left, bounds.Right, bounds.Bottom))
                    soft = new(new OverviewDesktopDrop(id), Soft: true);
            }
            if (soft is not null) return soft;
        }

        if (FindTopBarDesktop?.Invoke(_screen.X + x, _screen.Y + y) is { } desktop)
        {
            var bars = GetOverviewBarBounds?.Invoke();
            var lowerReach = bars is { Count: > 1 } && _screen.Y + y >= bars[1].Y + bars[1].Height;
            if (!lowerReach || approachesStrip)
                return new(new OverviewDesktopDrop(desktop), Soft: lowerReach);
        }

        if (OverviewDropTargeting.RaisedCardProbeY(point.Y, CardTop + _pressPoint.Y,
            _pressPoint.Y - _pressBounds.Y) is { } probeY)
        {
            // The unclamped leading edge can reach the desktop strip even when
            // the drag handle is lower down and the tile cannot cover the bar.
            if (!_desktopDetailsVisible &&
                FindTopBarDesktop?.Invoke(_screen.X + x, _screen.Y + probeY * _scale) is { } projected)
                return new(new OverviewDesktopDrop(projected), Soft: true);

            if (_desktopDetailsVisible)
            {
                foreach (var (id, (card, _)) in _desktopDropTargets)
                {
                    var bounds = DesktopDropBounds(card);
                    if (bounds.Contains(new Point(point.X, probeY)) ||
                        OverviewDropTargeting.IsBelowCard(point.X, probeY, bounds.Left, bounds.Right, bounds.Bottom))
                        return new(new OverviewDesktopDrop(id), Soft: true);
                }
            }
        }

        var direction = OverviewDropTargeting.SideDirection(point.X, _width, deltaX, deltaY);
        if (direction == 0) return null;
        if (VirtualDesktopStrip.ResolveEdgeTarget(_dropDesktops, direction) is { } target)
            return new(new OverviewDesktopDrop(target.Desktop, direction, target.Create), Soft: true);
        return VirtualDesktopStrip.AdjacentDesktop(_dropDesktops, direction) is { } adjacent
            ? new DropHit(new OverviewDesktopDrop(adjacent, direction), Soft: true) : null;
    }

    private Rect DesktopDropBounds(FrameworkElement card) => card.TransformToVisual((UIElement)Content)
        .TransformBounds(new Rect(0, 0, card.ActualWidth, card.ActualHeight));

    private bool CanCommitDesktopDrop(DropHit hit) => !hit.Soft ||
        OverviewDropTargeting.CanCommitForgivingTarget(hit.Target == _hoveredDrop,
            System.Diagnostics.Stopwatch.GetElapsedTime(_dropCueStarted).TotalMilliseconds);

    private void UpdateDropFeedback(DropHit? hit)
    {
        var drop = hit?.Target;
        var changed = drop != _hoveredDrop;
        if (changed)
        {
            ResetDropHighlight();
            _hoveredDrop = drop;
            _dropCueStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            _dropCueSettled = false;
            if (drop is { EdgeDirection: 0 } card)
            {
                if (_desktopDropTargets.TryGetValue(card.Desktop, out var item))
                {
                    _highlightedDesktop = item.Badge;
                    item.Badge.Visibility = Visibility.Visible;
                }
                HighlightTopBarDesktop?.Invoke(card.Desktop);
            }
        }
        var ready = hit is { } candidate && CanCommitDesktopDrop(candidate);
        if (changed || _dropReady != ready)
        {
            _dropReady = ready;
            _status.Text = drop switch
            {
                null => "Перетащи окно под карточку стола или к краю экрана",
                _ when !ready => "Задержи окно здесь на мгновение",
                { Create: true } => "Отпусти, чтобы создать стол и перенести окно",
                { } target => "Отпусти, чтобы перенести окно: " +
                    (_dropDesktops.FirstOrDefault(desk => desk.Id == target.Desktop)?.Name ?? "другой рабочий стол"),
            };
        }
        if (_dropCueSettled || drop is not { EdgeDirection: not 0 } side) return;

        var progress = _themes.ReduceMotion ? 1 : UiFrameLoop.Ease(UiFrameLoop.Progress(_dropCueStarted, 255));
        var screen = new PixelRect(_screen.X, _screen.Y, _screen.Width, _screen.Height);
        if (_dropEdgeCue.ShowFrame(screen, screen, side.EdgeDirection, side.Create, progress,
            ToCueColor(_overviewFill.Color), ToCueColor(_overviewAccent.Color), ToCueColor(_overviewPrimary.Color)))
        {
            OverlayWindow.RaiseTopMost(_dropEdgeCue.Handle);
            _dropCueSettled = progress >= 1;
        }
    }

    private static uint ToCueColor(global::Windows.UI.Color color) =>
        ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    private void ResetDropHighlight()
    {
        _hoveredDrop = null;
        if (_highlightedDesktop is { } badge)
        {
            badge.Visibility = Visibility.Collapsed;
            _highlightedDesktop = null;
        }
        HighlightTopBarDesktop?.Invoke(null);
        _dropEdgeCue.Hide();
    }

    private void ClearDropFeedback()
    {
        if (_dropHintBackup is null) return;
        ResetDropHighlight();
        _dropReady = false;
        _dropDesktops = [];
        _status.Text = _dropHintBackup;
        _dropHintBackup = null;
    }

    public PixelRect? GetSelectionBounds(int index, bool previewOnly = false)
    {
        var tile = _tiles.FirstOrDefault(candidate => candidate.Index == index);
        if (tile is null) return null;
        var preview = previewOnly ? tile.AppliedPreviewFrame : null;
        return new PixelRect(
            _screen.X + Pixels(tile.Bounds.X + (preview?.X ?? 0)),
            _screen.Y + Pixels(CardTop + tile.Bounds.Y + (preview?.Y ?? 0)),
            Pixels(preview?.Width ?? tile.Bounds.Width), Pixels(preview?.Height ?? tile.Bounds.Height));
    }

    public void ResizeSelection(int index, int direction)
    {
        if (_commitHandoff) return;

        KeepPanelsAbove?.Invoke(_hwnd);
        var tile = _tiles.FirstOrDefault(candidate => candidate.Index == index);
        if (tile is null)
        {
            return;
        }

        var previous = tile.Bounds;
        var scale = direction > 0 ? 1.1 : 1 / 1.1;
        var bounds = ConstrainResize(tile, previous, previous.Width * scale, previous.Height * scale);
        if (!ApplyResize(tile, bounds)) return;
        var placementKey = (_monitorId, tile.Handle, _windows[index].ProcessId);
        _customBounds[placementKey] = bounds;
        _placementsDirty = true;
    }

    private void SavePlacements()
    {
        if (!_placementsDirty)
        {
            return;
        }

        try
        {
            _store.SaveOverviewPlacements(_customBounds.Select(entry =>
                new OverviewPlacement(entry.Key.Monitor, entry.Key.Window, entry.Key.ProcessId,
                    entry.Value.X, entry.Value.Y, entry.Value.Width, entry.Value.Height)));
            _placementsDirty = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PersistenceException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Could not save overview placements.");
        }
    }

    private void RaisePreview(PreviewTile tile)
    {
        if (tile.ZIndex != 0 && tile.ZIndex == _tileZIndex)
        {
            return;
        }

        tile.ZIndex = ++_tileZIndex;
        _previewOrder[(tile.Handle, _windows[tile.Index].ProcessId)] = tile.ZIndex;
        Canvas.SetZIndex(tile.Border, tile.ZIndex);
        RefreshPreviewLayers();
    }

    private PreviewTile? HitTile(Point point)
    {
        PreviewTile? hit = null;
        foreach (var tile in _tiles)
        {
            if (tile.Bounds.Contains(point) && (hit is null || tile.ZIndex >= hit.ZIndex))
            {
                hit = tile;
            }
        }

        return hit;
    }

    private double CanvasHeight => Math.Max(1, _height - CardTop);

    internal void UpdateDesktopPanelLayout()
    {
        if (!_presenting) return;
        if (UpdatePreviewBarClip()) RefreshPreviewLayers();
        if (_pressed is not null) return;
        if (GetAttachedBarPalette?.Invoke(_monitorId) is { } current && current != _attachedPanelPalette)
        {
            _attachedPanelPalette = current;
            ApplyOverviewPalette(current);
            UpdateSelection(snap: true);
            RefreshPreviewLayers();
        }
        _desktopPanelFootprint = ReadDesktopPanelFootprint();
        var needed = OverviewHeaderReservation.Grow(_overviewHeaderSpace, CompactTopBarHeight,
            _desktopPanelFootprint?.Bottom, Gap);
        if (!_desktopDetailsVisible && needed > _overviewHeaderSpace)
            Refresh(_windows, _selectedIndex);
    }

    private bool UpdatePreviewBarClip()
    {
        var bottom = 0;
        if (GetOverviewBarBounds?.Invoke() is { } bounds)
        {
            foreach (var bar in bounds)
            {
                if (bar.X >= _screen.X + _screen.Width || bar.X + bar.Width <= _screen.X ||
                    bar.Y >= _screen.Y + _screen.Height)
                    continue;

                bottom = Math.Max(bottom, bar.Y + bar.Height - _screen.Y);
            }
        }

        var changed = _previewBarBottom != bottom;
        _previewBarBottom = bottom;
        var clipBottom = bottom / _scale;
        SetPreviewClip(_cards, Math.Max(0, clipBottom - CardTop), CanvasHeight);
        SetPreviewClip(_desktopScroll, clipBottom, CardTop);
        return changed;
    }

    private void SetPreviewClip(UIElement target, double top, double height)
    {
        if (top <= 0)
        {
            target.Clip = null;
            return;
        }

        var bounds = new Rect(0, top, _width, Math.Max(0, height - top));
        if (target.Clip is RectangleGeometry geometry)
        {
            if (geometry.Rect != bounds) geometry.Rect = bounds;
        }
        else
        {
            target.Clip = new RectangleGeometry { Rect = bounds };
        }
    }

    private Rect? ReadDesktopPanelFootprint()
    {
        Rect? footprint = null;
        foreach (var obstacle in TopBarObstacles())
        {
            if (footprint is null || obstacle.Bottom > footprint.Value.Bottom)
            {
                footprint = obstacle;
            }
        }

        return footprint;
    }

    private double AutomaticHeight => Math.Max(1, (DockObstacle()?.Top ?? CanvasHeight) - StatusHeight);

    private Rect? DockObstacle()
    {
        if (_getDockBounds() is not { } dock)
        {
            return null;
        }

        var left = Math.Max(0, (dock.X - _screen.X) / _scale);
        var top = Math.Max(0, (dock.Y - _screen.Y) / _scale - CardTop);
        var right = Math.Min(_width, (dock.X + dock.Width - _screen.X) / _scale);
        var bottom = Math.Min(CanvasHeight, (dock.Y + dock.Height - _screen.Y) / _scale - CardTop);
        return right > left && bottom > top ? new Rect(left, top, right - left, bottom - top) : null;
    }

    private IEnumerable<Rect> TopBarObstacles()
    {
        if (_desktopDetailsVisible)
        {
            yield break;
        }

        yield return new Rect(0, 0, _width, CompactTopBarHeight + Gap);
        var bounds = GetOverviewBarBounds?.Invoke();
        if (bounds is not { Count: > 1 })
        {
            // The top bar is measured in a separate window after the overview opens.
            yield return new Rect(0, 0, _width, Math.Min(180, CanvasHeight / 3));
            yield break;
        }

        foreach (var bar in bounds)
        {
            var left = (bar.X - _screen.X) / _scale;
            var top = (bar.Y - _screen.Y) / _scale;
            if (left < _width && left + bar.Width / _scale > 0 && top < CanvasHeight && top + bar.Height / _scale > 0)
            {
                yield return new Rect(left - Gap / 2, Math.Max(0, top), bar.Width / _scale + Gap,
                    bar.Height / _scale + Gap / 2);
            }
        }
    }

    private Rect ConstrainMove(Rect desired, Rect fallback)
    {
        var width = Math.Min(desired.Width, _width);
        var height = Math.Min(desired.Height, CanvasHeight);
        var x = Math.Clamp(desired.X, 0, _width - width);
        var y = Math.Clamp(desired.Y, 0, CanvasHeight - height);
        var candidate = new Rect(x, y, width, height);
        var obstacles = TopBarObstacles().ToList();
        if (DockObstacle() is { } dock)
        {
            obstacles.Add(dock);
        }

        if (!obstacles.Any(obstacle => Overlaps(candidate, obstacle)))
        {
            return candidate;
        }

        var best = fallback;
        var distance = double.PositiveInfinity;
        foreach (var obstacle in obstacles.Where(obstacle => Overlaps(candidate, obstacle)))
        {
            Rect[] options =
            [
                new(obstacle.Left - width, y, width, height),
                new(obstacle.Right, y, width, height),
                new(x, obstacle.Top - height, width, height),
                new(x, obstacle.Bottom, width, height),
            ];
            foreach (var option in options)
            {
                if (option.Left < 0 || option.Top < 0 || option.Right > _width || option.Bottom > CanvasHeight ||
                    obstacles.Any(other => Overlaps(option, other)))
                {
                    continue;
                }

                var offset = Math.Abs(option.X - x) + Math.Abs(option.Y - y);
                if (offset < distance)
                {
                    distance = offset;
                    best = option;
                }
            }
        }

        return best;
    }

    private Rect ConstrainResize(PreviewTile tile, Rect start, double desiredWidth, double desiredHeight)
    {
        var obstacles = TopBarObstacles().Concat(_tiles.Where(other => other != tile).Select(other => other.Bounds));
        if (DockObstacle() is { } dock) obstacles = obstacles.Append(dock);
        var limited = OverviewCardLayout.LimitResize(ToOverviewRect(start), desiredWidth, desiredHeight,
            new OverviewCardRect(0, 0, _width, CanvasHeight), obstacles.Select(ToOverviewRect));
        return new Rect(limited.X, limited.Y, limited.Width, limited.Height);
    }

    private static OverviewCardRect ToOverviewRect(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private bool ApplyResize(PreviewTile tile, Rect bounds)
    {
        var old = tile.Bounds;
        if (Pixels(old.Width) == Pixels(bounds.Width) && Pixels(old.Height) == Pixels(bounds.Height))
            return false;

        ApplyTileBounds(tile, bounds);
        // Keep lower thumbnails in sync only while unwinding a pre-existing
        // overlap. Normally no other thumbnail destination changes at all.
        if (_tiles.Any(other => other != tile && (Overlaps(old, other.Bounds) || Overlaps(bounds, other.Bounds))))
            RefreshPreviewLayers();
        else
            UpdateThumbnail(tile);
        return true;
    }

    private static bool Overlaps(Rect first, Rect second) =>
        first.Left < second.Right && first.Right > second.Left &&
        first.Top < second.Bottom && first.Bottom > second.Top;

    private static void ApplyTileBounds(PreviewTile tile, Rect bounds)
    {
        var aspect = tile.Thumbnail?.AspectRatio ?? (tile.Frame is { Height: > 0 } frame
            ? frame.Width / (double)frame.Height : tile.PreviewAspect);
        var preview = OverviewCardLayout.FitPreview(new OverviewCardRect(bounds.X, bounds.Y,
            Math.Max(1, bounds.Width - 6), Math.Max(1, bounds.Height - TitleHeight - 6)), aspect);
        bounds = new Rect(preview.X, preview.Y, preview.Width + 6, preview.Height + TitleHeight + 6);
        tile.Bounds = bounds;
        tile.Border.Width = bounds.Width;
        tile.Border.Height = bounds.Height;
        Canvas.SetLeft(tile.Border, bounds.X);
        Canvas.SetTop(tile.Border, bounds.Y);
    }

    private byte ThumbnailOpacity => (byte)Math.Round(_previewOpacity * byte.MaxValue *
        (_editingDesktop ? (_desktopDialogBounds is null ? 0 : 0.48) : 1));

    private void RefreshPreviewLayers()
    {
        RefreshTaskViewThumbnails(resample: false);
        foreach (var tile in _tiles)
        {
            UpdateThumbnail(tile);
        }
    }

    private void OnPreviewTick()
    {
        if (!_presenting || _commitHandoff || _commitAt != 0) return;

        UpdatePreviewBarClip();
        RefreshTaskViewThumbnails(resample: true);
        var now = Environment.TickCount64;
        if (_frameCapture is { IsCompleted: true } capture)
        {
            _frameCapture = null;
            if (capture.IsCompletedSuccessfully && capture.Result is { } frame &&
                _captureWindow.Exists && !_captureWindow.IsCaptureExcluded)
            {
                _previewFrames[_captureWindow] = (frame, now);
                if (_previewFrames.Count > 24)
                {
                    _previewFrames.Remove(_previewFrames.MinBy(entry => entry.Value.CapturedAt).Key);
                }
            }
        }

        foreach (var tile in _tiles)
        {
            var source = tile.Source;
            var excluded = !source.Exists || source.IsCaptureExcluded;
            if (excluded) _previewFrames.Remove(source);
            var cached = !excluded && _previewFrames.TryGetValue(source, out var saved) &&
                now - saved.CapturedAt < 300_000 ? saved.Frame : null;
            if (!ReferenceEquals(cached, tile.Frame))
            {
                tile.Frame = cached;
                SetPreviewImage(tile.Snapshot, cached);
            }

            var live = !excluded && DesktopThumbnail.CanUseLiveSource(source.Handle);
            var systemSnapshot = !excluded && !live && cached is null &&
                DesktopThumbnail.IsMinimizedSource(source.Handle);
            tile.UseSystemThumbnail = live || systemSnapshot;
            if (tile.Thumbnail is not null &&
                (!tile.UseSystemThumbnail || !tile.Thumbnail.RefreshSourceSize()))
            {
                ClearTileThumbnails(tile);
                tile.RetryAfter = now;
            }
            if (tile.Thumbnail is not null)
            {
                foreach (var extra in tile.ExtraThumbnails) _ = extra.RefreshSourceSize();
            }
            UpdateThumbnail(tile);
        }

        if (_frameCapture is not null || _tiles.Count == 0) return;
        for (var i = 0; i < _tiles.Count; i++)
        {
            _captureCursor %= _tiles.Count;
            var tile = _tiles[_captureCursor++];
            if (tile.CaptureAfter > now || !tile.UseSystemThumbnail ||
                !DesktopThumbnail.CanUseLiveSource(tile.Source.Handle))
            {
                continue;
            }

            tile.CaptureAfter = now + (tile.Thumbnail is null ? 800 : 3200);
            var source = tile.Source;
            _captureWindow = source;
            _frameCapture = Task.Run(() => WindowPreviewFrame.Capture(source));
            break;
        }
    }

    private static void SetPreviewImage(Image image, WindowPreviewFrame? frame)
    {
        if (frame is null)
        {
            image.Source = null;
            return;
        }
        var bitmap = new WriteableBitmap(frame.Width, frame.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(frame.Bgra);
        }
        bitmap.Invalidate();
        image.Source = bitmap;
    }

    private void RefreshThumbnailOpacity()
    {
        RefreshTaskViewThumbnails(resample: false);
        var opacity = ThumbnailOpacity;
        foreach (var tile in _tiles)
        {
            if (tile.Thumbnail is not null) ApplyThumbnailFragments(tile, opacity);
        }
    }

    private void UpdateThumbnail(PreviewTile tile)
    {
        if (!_presenting || _commitHandoff || _commitAt != 0 || _revealPreviewsRemoved)
        {
            return;
        }

        if (tile.Thumbnail is null && tile.UseSystemThumbnail && Environment.TickCount64 >= tile.RetryAfter)
        {
            tile.RetryAfter = Environment.TickCount64 + 500;
            tile.Thumbnail = CreateThumbnail(tile);
        }

        if (tile.Thumbnail is not { } thumbnail)
        {
            ShowThumbnailFallback(tile);
            return;
        }

        if (tile.Frame is null && DesktopThumbnail.IsMinimizedSource(tile.Source.Handle))
        {
            ShowPreviewIcon(tile);
        }
        else if (tile.Fallback is not null)
        {
            tile.Fallback.Visibility = Visibility.Collapsed;
        }

        FitSource(tile, thumbnail.AspectRatio);
        var bounds = tile.Bounds;
        var full = PixelFromTaskRect(bounds.X + 3, CardTop + bounds.Y + 3,
            bounds.Width - 6, bounds.Height - TitleHeight - 6);
        tile.FullThumbnailBounds = full;
        SetPreviewFrame(tile, new OverviewCardRect(full.X / _scale - bounds.X,
            full.Y / _scale - CardTop - bounds.Y, full.Width / _scale, full.Height / _scale));
        var fragments = tile.VisibleFragments;
        fragments.Clear();
        fragments.Add(full);
        ClipThumbnailsToOverviewBar(fragments);

        var closeCorner = CloseButtonInset + CloseButtonSize + tile.Border.BorderThickness.Right + 1;
        SubtractThumbnailCover(fragments, PixelFromTaskRect(bounds.Right - closeCorner,
            CardTop + bounds.Top, closeCorner, closeCorner));

        // DWM thumbnails are drawn above XAML. Cut out the entire higher card so its
        // title and fallback content stay visible as well as its live preview.
        foreach (var higher in _tiles)
        {
            if (fragments.Count == 0) break;
            if (higher.ZIndex < tile.ZIndex || (higher.ZIndex == tile.ZIndex && higher.Index <= tile.Index))
            {
                continue;
            }

            var cover = higher.Bounds;
            var left = Pixels(cover.Left);
            var top = Pixels(CardTop + cover.Top);
            SubtractThumbnailCover(fragments, new PixelRect(left, top,
                Pixels(cover.Right) - left, Pixels(CardTop + cover.Bottom) - top));
        }
        if (_desktopDialogBounds is { } dialog)
        {
            SubtractThumbnailCover(fragments, dialog);
        }

        ApplyThumbnailFragments(tile, ThumbnailOpacity);
    }

    private void ClipThumbnailsToOverviewBar(List<PixelRect> fragments)
    {
        if (_previewBarBottom > 0)
            SubtractThumbnailCover(fragments, new PixelRect(0, 0, _screen.Width, _previewBarBottom));
    }

    private void ApplyThumbnailFragments(PreviewTile tile, byte opacity)
    {
        var full = tile.FullThumbnailBounds;
        var fragments = tile.VisibleFragments;
        if (!tile.Thumbnail!.UpdateClippedBounds(full, fragments.Count > 0 ? fragments[0] : full,
                fragments.Count > 0 ? opacity : (byte)0))
        {
            ShowThumbnailFallback(tile);
            return;
        }
        for (var i = 1; i < fragments.Count; i++)
        {
            if (tile.ExtraThumbnails.Count < i)
            {
                var extra = CreateThumbnail(tile);
                if (extra is null)
                {
                    ShowThumbnailFallback(tile);
                    return;
                }
                tile.ExtraThumbnails.Add(extra);
            }

            if (!tile.ExtraThumbnails[i - 1].UpdateClippedBounds(full, fragments[i], opacity))
            {
                ShowThumbnailFallback(tile);
                return;
            }
        }

        for (var i = Math.Max(0, fragments.Count - 1); i < tile.ExtraThumbnails.Count; i++)
        {
            _ = tile.ExtraThumbnails[i].UpdateClippedBounds(full, full, 0);
        }
        ApplyPreviewCorners(tile, opacity);
    }

    private void ApplyPreviewCorners(PreviewTile tile, byte opacity)
    {
        var full = tile.FullThumbnailBounds;
        var fragments = tile.VisibleFragments;
        if (opacity == 0 || fragments.Count == 0 || full.Width < 2 || full.Height < 2)
        {
            tile.CornerSurface?.Hide();
            tile.CornerOpacity = 0;
            return;
        }

        var color = ToCueColor(_overviewFill.Color);
        var repaint = tile.CornerBounds != full || tile.CornerColor != color ||
            !tile.CornerFragments.SequenceEqual(fragments);
        if (!repaint && tile.CornerOpacity == opacity) return;

        if (repaint)
        {
            var length = checked(full.Width * full.Height * 4);
            if (tile.CornerPixels.Length < length) tile.CornerPixels = new byte[length];
            RoundedThumbnailMask.Paint(full, fragments, Pixels(PreviewCornerRadius), color, tile.CornerPixels);
            tile.CornerBounds = full;
            tile.CornerColor = color;
            tile.CornerFragments.Clear();
            tile.CornerFragments.AddRange(fragments);
        }

        tile.CornerSurface ??= new LayeredDockArtwork(_hwnd, clickThrough: true);
        var bounds = full with { X = full.X + _screen.X, Y = full.Y + _screen.Y };
        if (tile.CornerSurface.Present(bounds, tile.CornerPixels, opacity, refreshPixels: repaint))
            tile.CornerOpacity = opacity;
        else
        {
            tile.CornerSurface.Hide();
            tile.CornerOpacity = 0;
            // Do not suppress the next paint if the native surface failed.
            tile.CornerBounds = default;
        }
    }

    private static void SubtractThumbnailCover(List<PixelRect> fragments, PixelRect cover)
    {
        for (var i = fragments.Count - 1; i >= 0; i--)
        {
            var part = fragments[i];
            var x1 = Math.Max(part.X, cover.X);
            var y1 = Math.Max(part.Y, cover.Y);
            var x2 = Math.Min(part.X + part.Width, cover.X + cover.Width);
            var y2 = Math.Min(part.Y + part.Height, cover.Y + cover.Height);
            if (x1 >= x2 || y1 >= y2)
            {
                continue;
            }

            fragments.RemoveAt(i);
            AddFragment(fragments, part.X, part.Y, part.Width, y1 - part.Y);
            AddFragment(fragments, part.X, y2, part.Width, part.Y + part.Height - y2);
            AddFragment(fragments, part.X, y1, x1 - part.X, y2 - y1);
            AddFragment(fragments, x2, y1, part.X + part.Width - x2, y2 - y1);
        }
    }

    private static void AddFragment(List<PixelRect> fragments, int x, int y, int width, int height)
    {
        if (width > 0 && height > 0)
        {
            fragments.Add(new PixelRect(x, y, width, height));
        }
    }

    private DesktopThumbnail? CreateThumbnail(PreviewTile tile) => DesktopThumbnail.TryCreate(
        _hwnd, (nint)tile.Handle,
        Pixels(tile.Bounds.X + 3), Pixels(CardTop + tile.Bounds.Y + 3),
        Pixels(tile.Bounds.Width - 6), Pixels(tile.Bounds.Height - TitleHeight - 6), opacity: 0);

    private static void ClearTileThumbnails(PreviewTile tile)
    {
        tile.Thumbnail?.Dispose();
        tile.Thumbnail = null;
        tile.CornerSurface?.Dispose();
        tile.CornerSurface = null;
        tile.CornerBounds = default;
        tile.CornerOpacity = 0;
        foreach (var extra in tile.ExtraThumbnails) extra.Dispose();
        tile.ExtraThumbnails.Clear();
    }

    private static void SetPreviewFrame(PreviewTile tile, OverviewCardRect preview)
    {
        if (tile.AppliedPreviewFrame == preview) return;
        var radius = Math.Min(PreviewCornerRadius, Math.Min(preview.Width, preview.Height) / 2);
        tile.Snapshot.Width = preview.Width;
        tile.Snapshot.Height = preview.Height;
        tile.Snapshot.Margin = new Thickness(preview.X, preview.Y, 0, 0);
        if (tile.SnapshotClip is null)
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(tile.Snapshot);
            tile.SnapshotClip = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(tile.SnapshotClip);
        }
        tile.SnapshotClip.Size = new System.Numerics.Vector2((float)preview.Width, (float)preview.Height);
        tile.SnapshotClip.CornerRadius = new System.Numerics.Vector2((float)radius);
        tile.AppliedPreviewFrame = preview;
    }

    private static void FitSource(PreviewTile tile, double aspect)
    {
        var bounds = tile.Bounds;
        if (Math.Abs(bounds.Width - 6 - (bounds.Height - TitleHeight - 6) * aspect) > 1)
            ApplyTileBounds(tile, bounds);
    }

    private void ShowThumbnailFallback(PreviewTile tile)
    {
        ClearTileThumbnails(tile);
        var aspect = tile.Frame is { Height: > 0 } frame ? frame.Width / (double)frame.Height : tile.PreviewAspect;
        if (tile.Frame is not null) FitSource(tile, aspect);
        SetPreviewFrame(tile, new OverviewCardRect(3, 3, tile.Bounds.Width - 6, tile.Bounds.Height - TitleHeight - 6));
        if (tile.Frame is not null)
        {
            if (tile.Fallback is not null) tile.Fallback.Visibility = Visibility.Collapsed;
            return;
        }

        ShowPreviewIcon(tile);
    }

    private void ShowPreviewIcon(PreviewTile tile)
    {
        if (tile.Fallback is null)
        {
            var window = _windows[tile.Index];
            var icon = CreateDesktopWindowIcon(new DesktopWindowInfo(window.Title, window.ExecutablePath), size: 32);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 0, TitleHeight);
            ((Grid)tile.Border.Child).Children.Insert(1, icon);
            tile.Fallback = icon;
        }

        tile.Fallback.Visibility = Visibility.Visible;
    }

    private int Pixels(double value) => (int)Math.Round(value * _scale);

    private void ClearThumbnails()
    {
        foreach (var tile in _tiles)
        {
            ClearTileThumbnails(tile);
        }
    }

    private sealed class PreviewTile(int index, long handle, Border border, Rect bounds, Image snapshot,
        double previewAspect, SolidColorBrush captionFill, FontIcon marker, TextBlock label, TextBlock grip,
        Border hoverOutline, Button closeButton, Action closeAction)
    {
        public int Index { get; } = index;
        public SolidColorBrush CaptionFill { get; } = captionFill;
        public Border HoverOutline { get; } = hoverOutline;
        public FontIcon Marker { get; } = marker;
        public TextBlock Label { get; } = label;
        public TextBlock Grip { get; } = grip;
        public Button CloseButton { get; } = closeButton;
        public Action CloseAction { get; } = closeAction;
        public bool IsSelected { get; set; }
        public long Handle { get; } = handle;
        public Border Border { get; } = border;
        public Rect Bounds { get; set; } = bounds;
        public DesktopThumbnail? Thumbnail { get; set; }
        public PreviewWindowIdentity Source { get; } = PreviewWindowIdentity.Read((nint)handle);
        public Image Snapshot { get; } = snapshot;
        public double PreviewAspect { get; } = previewAspect;
        public OverviewCardRect? AppliedPreviewFrame { get; set; }
        public Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? SnapshotClip { get; set; }
        public WindowPreviewFrame? Frame { get; set; }
        public bool UseSystemThumbnail { get; set; }
        public long RetryAfter { get; set; }
        public long CaptureAfter { get; set; }
        public UIElement? Fallback { get; set; }
        public PixelRect FullThumbnailBounds { get; set; }
        public List<PixelRect> VisibleFragments { get; } = new(8);
        public LayeredDockArtwork? CornerSurface { get; set; }
        public List<PixelRect> CornerFragments { get; } = new(8);
        public byte[] CornerPixels { get; set; } = [];
        public PixelRect CornerBounds { get; set; }
        public uint CornerColor { get; set; }
        public byte CornerOpacity { get; set; }
        public List<DesktopThumbnail> ExtraThumbnails { get; } = [];
        public int ZIndex { get; set; }
    }

}
