using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.App.Presentation;
using GlazeShell.Windows.Applications;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.App.Theming;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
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

internal sealed class AppSwitcherWindow : Window
{
    private const double Gap = 18;
    private const double TitleHeight = 30;
    private const double DesktopStripHeight = 172;
    private const double CompactTopBarHeight = 30;
    private bool _desktopDetailsVisible;
    private double _overviewHeaderSpace;
    private Rect? _desktopPanelFootprint;
    private double CardTop => _desktopDetailsVisible ? DesktopStripHeight : 0;
    private const double DesktopTopPadding = 44;
    private const double ResizeGripSize = 28;
    private const double StatusHeight = 26;
    private const int MaxColumns = 4;
    private const double TabRowTolerance = 60;

    private readonly ThemeApplicator _themes;
    private readonly Image _wallpaper = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    private string? _wallpaperPath;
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
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
    private readonly Dictionary<(string Monitor, long Window, int ProcessId), Rect> _customBounds = [];
    private readonly Dictionary<string, BitmapImage> _desktopWallpapers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IconPixels?>> _desktopIconRequests = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PreviewTile> _tiles = [];
    private readonly DispatcherQueueTimer _pointerTimer;
    private readonly UiFrameLoop _motion;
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
    private Button? _desktopActionPressed;
    private Button? _lastDesktopAction;
    private long _lastDesktopActionAt;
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
        var root = new Grid { Background = Brush("GlazeTopBarGlassBrush") };
        Grid.SetRowSpan(_wallpaper, 2);
        root.Children.Add(_wallpaper);
        var shade = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(82, 10, 12, 23)),
            IsHitTestVisible = false,
        };
        Grid.SetRowSpan(shade, 2);
        root.Children.Add(shade);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        root.RowDefinitions.Add(new RowDefinition());

        _desktopScroll = new ScrollViewer
        {
            Content = _desktopStrip,
            Visibility = Visibility.Collapsed,
            Background = Brush("GlazeTopBarGlassBrush"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(Gap, DesktopTopPadding, Gap, 0),
        };
        root.Children.Add(_desktopScroll);
        Grid.SetRow(_cards, 1);
        root.Children.Add(_cards);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        _status.VerticalAlignment = VerticalAlignment.Bottom;
        _status.IsHitTestVisible = false;
        _status.Margin = new Thickness(Gap, 0, Gap, 4);
        root.Children.Add(_status);
        themes.ApplyFromSettings(root, root);
        SystemBackdrop = themes.CreatePanelBackdrop(PanelSurface.TopBar);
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
            _motion.Stop();
            _pointerTimer.Stop();
            _previewRetry.Stop();
            _pointerTimer.Tick -= OnPointerTick;
            ClearThumbnails();
            (SystemBackdrop as IDisposable)?.Dispose();
        };
    }

    public event Action<int>? ItemActivated;
    internal event Action? PreviewInteractionCompleted;
    internal Action<nint>? KeepPanelsAbove { get; set; }
    internal bool HasPressedPreview => _pressed is not null && OverlayWindow.IsLeftButtonDown();

    public event Action<VirtualDesktopSlot, bool>? EditDesktopRequested;

    public event Action<Guid>? DesktopSwitchRequested;
    internal Func<int, Guid, bool>? MovePreviewToDesktop { get; set; }
    internal Func<bool>? CanMovePreviewToDesktop { get; set; }
    internal Func<double, double, Guid?>? FindTopBarDesktop { get; set; }
    private readonly Dictionary<Button, Guid> _desktopDropTargets = [];

    public event Action? DesktopListChanged;

    public int Columns { get; private set; } = 1;

    public bool ShowOverview(IReadOnlyList<SwitchableWindow> windows, int selectedIndex, MonitorInfo monitor, bool compactDesktopStrip)
    {
        if (_presenting) HideOverview();
        var bounds = monitor.Bounds;
        _scale = monitor.ScaleFactor;
        _monitorId = monitor.Id;
        _screen = new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        AppWindow.MoveAndResize(_screen);
        _width = bounds.Width / _scale;
        _height = bounds.Height / _scale;
        _desktopStrip.MinWidth = Math.Max(0, _width - 2 * Gap);
        UpdateWallpaper();
        var desktops = VirtualDesktopStrip.Read();
        if (desktops.FirstOrDefault(desktop => desktop.IsCurrent)?.Id is { } currentDesktop)
        {
            _ = VirtualDesktopStrip.PlaceWindowOnDesktop(_hwnd, currentDesktop);
        }

        _pageAt = 0;
        _commitAt = 0;
        _commitHandoff = false;
        _previewOpacity = _themes.ReduceMotion ? 1 : 0;
        ((UIElement)Content).Opacity = _previewOpacity;
        _windows = windows;
        SetDesktopDetails(!compactDesktopStrip);
        Refresh(windows, selectedIndex);
        if (!OverlayWindow.IsAltKeyDown())
        {
            HideOverview();
            return false;
        }

        _appearAt = _themes.ReduceMotion ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        OverlayWindow.ShowWithoutActivation(_hwnd);
        OverlayWindow.RaiseTopMost(_hwnd);
        _desktopActionPressed = null;
        _leftDown = OverlayWindow.IsLeftButtonDown();
        _presenting = true;
        _captureCursor = Math.Max(0, _tiles.FindIndex(tile => tile.Index == selectedIndex));
        OnPreviewTick();
        _previewRetry.Start();
        _pointerTimer.Start();
        if (_appearAt != 0) _motion.Start();
        return true;
    }

    private void SetDesktopDetails(bool visible)
    {
        _desktopDetailsVisible = visible;
        _desktopScroll.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ((Grid)Content).RowDefinitions[0].Height = new GridLength(CardTop);
        if (visible)
        {
            PopulateDesktops(VirtualDesktopStrip.Read(), _windows);
        }
    }

    public void Refresh(IReadOnlyList<SwitchableWindow> windows, int selectedIndex)
    {
        _windows = windows;
        _page = -1;
        _desktopPanelFootprint = ReadDesktopPanelFootprint();
        _overviewHeaderSpace = _desktopDetailsVisible ? 0 :
            Math.Max(CompactTopBarHeight, (_desktopPanelFootprint?.Bottom ?? 0) + Gap);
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
            foreach (var tile in _tiles) tile.SelectionFrom = tile.Selection;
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
            ((UIElement)Content).Opacity = appearance;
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
        _selectionAnimating = false;
        var progress = snap ? 1 : UiFrameLoop.Ease(UiFrameLoop.Progress(_selectionAt, 170));
        var normal = ((SolidColorBrush)Brush("GlazeBorderBrush")).Color;
        var selected = ((SolidColorBrush)Brush("GlazeAccentBrush")).Color;
        foreach (var tile in _tiles)
        {
            var target = tile.Index == _selectedIndex ? 1.0 : 0.0;
            var value = progress >= 1 ? target : tile.SelectionFrom + (target - tile.SelectionFrom) * progress;

            _selectionAnimating |= value != target;
            if (tile.Selection != value || snap)
            {
                tile.Selection = value;
                tile.Outline.Color = GlazePalette.WithAlpha(
                    GlazePalette.Mix(normal, selected, value),
                    (byte)Math.Round(normal.A + (selected.A - normal.A) * value));
            }
        }
    }

    internal void SetDesktopSwitchProgress(double progress)
    {
        _appearAt = 0;
        _pageAt = 0;
        _cards.Opacity = 1;
        var opacity = 1 - progress;
        ((UIElement)Content).Opacity = opacity;
        _previewOpacity = opacity;
        RefreshThumbnailOpacity();
    }

    internal void ShowDesktopSwitchFailure() =>
        _status.Text = "Не удалось переключить рабочий стол.";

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
        _pointerTimer.Stop();
        _previewRetry.Stop();
        _desktopActionPressed = null;
        _pressed = null;
        _desktopScroll.Visibility = Visibility.Collapsed;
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
        if (animate && _presenting && !_themes.ReduceMotion && ((UIElement)Content).Opacity > 0)
        {
            _pointerTimer.Stop();
            _previewRetry.Stop();
            BeginCommitTransition();
            return;
        }
        _presenting = false;
        _previewRetry.Stop();
        _motion.Stop();
        _commitAt = _appearAt = _pageAt = 0;
        _desktopConfirmation?.TrySetResult(false);
        _cards.Opacity = 1;
        SavePlacements();
        _pointerTimer.Stop();
        _pressed = null;
        _desktopActionPressed = null;
        _dragging = _resizing = false;
        OverlayWindow.HideWithoutActivation(_hwnd);
        ClearThumbnails();
        _cards.Children.Clear();
        _tiles.Clear();
        _windows = [];
    }

    private void UpdateWallpaper()
    {
        var path = _themes.HighContrast ? null : DesktopWallpaper.ReadWallpaperPath();
        if (string.Equals(path, _wallpaperPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _wallpaperPath = path;
        _wallpaper.Source = Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile
            ? new BitmapImage(uri) { DecodePixelWidth = 2560 }
            : null;
    }

    private void PopulateDesktops(IReadOnlyList<VirtualDesktopSlot> desktops, IReadOnlyList<SwitchableWindow> currentWindows)
    {
        var palette = _themes.GetDesktopStripColors();
        var fill = new SolidColorBrush(palette.Fill);
        var primary = new SolidColorBrush(palette.Primary);
        var secondary = new SolidColorBrush(palette.Secondary);
        var border = new SolidColorBrush(palette.Border);
        var accent = new SolidColorBrush(palette.Accent);
        var windowsByDesktop = VirtualDesktopStrip.ReadWindows();
        _desktopActions.Clear();
        _desktopDropTargets.Clear();
        _desktops.Children.Clear();
        foreach (var desktop in desktops)
        {
            var preview = new Grid { Background = fill };
            if (GetDesktopWallpaper(desktop) is { } wallpaper)
            {
                preview.Children.Add(new Image { Source = wallpaper, Stretch = Stretch.UniformToFill });
            }

            var windows = desktop.IsCurrent
                ? currentWindows.Select(window => new DesktopWindowInfo(window.Title, window.ExecutablePath)).ToList()
                : desktop.Id is { } deskId ? windowsByDesktop.GetValueOrDefault(deskId) : null;
            if (windows is { Count: > 0 })
            {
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
            else if (preview.Children.Count == 0)
            {
                preview.Children.Add(new FontIcon
                {
                    Glyph = "\uE7F4",
                    FontSize = 24,
                    Foreground = secondary,
                });
            }
            var card = new StackPanel { Width = 160, Spacing = 5 };
            var thumbnail = new Border
            {
                Height = 86,
                BorderBrush = desktop.IsCurrent ? accent : border,
                BorderThickness = new Thickness(desktop.IsCurrent ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Child = preview,
            };
            if (desktop.Id is { } id)
            {
                var open = new Button
                {
                    Width = 160,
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
                if (!desktop.IsCurrent) _desktopDropTargets.Add(open, id);
                var actions = new Grid();
                actions.Children.Add(open);
                if (desktop.CanEdit && desktops.Count > 1)
                {
                    var remove = CreateDesktopAction(
                        "Удалить " + desktop.Name, () => EditDesktopRequested?.Invoke(desktop, true), secondary, "\uE711");
                    remove.Margin = new Thickness(0, 4, 4, 0);
                    remove.HorizontalAlignment = HorizontalAlignment.Right;
                    remove.VerticalAlignment = VerticalAlignment.Top;
                    remove.Background = fill;
                    actions.Children.Add(remove);
                }

                card.Children.Add(actions);
            }
            else
            {
                card.Children.Add(thumbnail);
            }

            var name = new TextBlock
            {
                Text = desktop.Name,
                Foreground = primary,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (desktop.CanEdit && desktop.Id is { } editableId)
            {
                var caption = new Grid { ColumnSpacing = 3 };
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                caption.ColumnDefinitions.Add(new ColumnDefinition());
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                caption.Children.Add(CreateDesktopAction("Добавить рабочий стол слева", () => InsertDesktop(editableId, false), secondary));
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
                Grid.SetColumn(rename, 1);
                caption.Children.Add(rename);
                var addRight = CreateDesktopAction("Добавить рабочий стол справа", () => InsertDesktop(editableId, true), secondary);
                Grid.SetColumn(addRight, 2);
                caption.Children.Add(addRight);
                card.Children.Add(new Border
                {
                    Background = fill,
                    CornerRadius = new CornerRadius(12),
                    Child = caption,
                });
            }
            else
            {
                card.Children.Add(new Border
                {
                    Background = fill,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(5, 3, 5, 3),
                    Child = name,
                });
            }
            _desktops.Children.Add(card);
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

        if (!_desktopWallpapers.TryGetValue(path, out var image))
        {
            if (_desktopWallpapers.Count >= 32)
            {
                _desktopWallpapers.Clear();
            }

            image = new BitmapImage(uri) { DecodePixelWidth = 360 };
            _desktopWallpapers.Add(path, image);
        }

        return image;
    }

    private Grid CreateDesktopWindowIcon(DesktopWindowInfo window, double size = 17, Brush? foreground = null)
    {
        var glyph = new FontIcon
        {
            Glyph = "\uE737",
            FontSize = size - 3,
            Foreground = foreground ?? Brush("GlazePanelCardTextSecondaryBrush"),
        };
        var content = new Grid { Width = size, Height = size };
        content.Children.Add(glyph);
        ToolTipService.SetToolTip(content, window.Title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(content, window.Title);
        if (window.ExecutablePath is { Length: > 0 } path)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            content.Children.Add(image);
            if (!_desktopIconRequests.TryGetValue(path, out var request))
            {
                if (_desktopIconRequests.Count >= 128)
                {
                    _desktopIconRequests.Clear();
                }

                request = Task.Run(() => ShellIconProvider.TryGetIcon(path, 32));
                _desktopIconRequests.Add(path, request);
            }

            _ = ApplyDesktopIconAsync(request, image, glyph);
        }

        return content;
    }

    private async Task ApplyDesktopIconAsync(Task<IconPixels?> request, Image image, FontIcon glyph)
    {
        try
        {
            var pixels = await request.ConfigureAwait(false);
            if (pixels is not null)
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (IconBitmap.Create(pixels) is { } icon)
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
        var button = new Button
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
        BindDesktopAction(button, label, action);
        return button;
    }

    private void BindDesktopAction(Button button, string label, Action action)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => InvokeDesktopAction(button, action);
        _desktopActions.Add((button, action));
    }

    private void InvokeDesktopAction(Button button, Action action)
    {
        var now = Environment.TickCount64;
        if (button == _lastDesktopAction && now - _lastDesktopActionAt < 250)
        {
            return;
        }

        _lastDesktopAction = button;
        _lastDesktopActionAt = now;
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

            var input = new TextBox { Text = desktop.Name, MaxLength = 128, Header = "Новое имя" };
            var dialog = new ContentDialog
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
                Title = "Переименовать рабочий стол",
                PrimaryButtonText = "Сохранить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                Content = input,
            };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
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
            _ = await dialog.ShowAsync();
        }
        finally
        {
            _editingDesktop = false;
            _desktopScroll.IsEnabled = true;
            OverlayWindow.SetNonActivating(_hwnd, true);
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
            Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
        };
        var message = new TextBlock
        {
            Text = $"«{desktop.Name}» будет закрыт. Открытые окна перейдут на соседний стол.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
        };
        var cancel = new Button { Content = "Отмена" };
        var confirm = new Button
        {
            Content = "Удалить стол",
            Background = Brush("AccentFillColorDefaultBrush"),
            Foreground = Brush("TextOnAccentFillColorPrimaryBrush"),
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
                    Background = Brush("GlazeSurfaceBrush"),
                    Child = CreateDesktopWindowIcon(window),
                };
                var card = new StackPanel { Width = 110, Spacing = 3 };
                card.Children.Add(surface);
                card.Children.Add(new TextBlock
                {
                    Text = window.Title,
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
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
            BorderBrush = Brush("GlazeBorderBrush"),
            Background = Brush("GlazePanelCardBrush"),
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

    private void BuildPage()
    {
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

        var rows = (count + Columns - 1) / Columns;
        var widths = new double[count];
        var heights = new double[count];
        var rowWidths = new double[rows];
        var rowHeights = new double[rows];

        for (var i = 0; i < count; i++)
        {
            var aspect = _windows[first + i].PreviewAspectRatio;
            var weight = 1.0 / (1 + (first + i) * 0.38);
            widths[i] = Math.Sqrt(weight * aspect);
            heights[i] = Math.Sqrt(weight / aspect);
            var row = i / Columns;
            rowWidths[row] += widths[i];
            rowHeights[row] = Math.Max(rowHeights[row], heights[i]);
        }

        var headerSpace = _overviewHeaderSpace;
        var availableHeight = Math.Max(1, AutomaticHeight - headerSpace);

        var scale = Math.Max(1, (availableHeight - (rows + 1) * Gap - rows * TitleHeight) / rowHeights.Sum());
        for (var row = 0; row < rows; row++)
        {
            var columns = Math.Min(Columns, count - row * Columns);
            scale = Math.Min(scale, Math.Max(1, _width - (columns + 1) * Gap) / rowWidths[row]);
        }

        var totalHeight = scale * rowHeights.Sum() + rows * TitleHeight + (rows - 1) * Gap;
        var top = headerSpace + Math.Max(0, (availableHeight - totalHeight) / 2);
        for (var row = 0; row < rows; row++)
        {
            var columns = Math.Min(Columns, count - row * Columns);
            var sideSpace = _width - scale * rowWidths[row] - (columns - 1) * Gap;
            var x = sideSpace / 2;
            for (var column = 0; column < columns; column++)
            {
                var i = row * Columns + column;
                var width = scale * widths[i];
                var height = scale * heights[i] + TitleHeight;
                AddCard(first + i, x, top, width, height);
                x += width + Gap;
            }

            top += scale * rowHeights[row] + TitleHeight + Gap;
        }

        RefreshPreviewLayers();
    }

    private void AddCard(int index, double x, double y, double width, double height)
    {
        var window = _windows[index];
        var label = new TextBlock
        {
            Text = window.IsMinimized ? $"{window.Title} · свёрнуто" : window.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = TitleHeight - 4,
            Foreground = Brush("GlazeGlassTextPrimaryBrush"),
        };
        var content = new Grid();
        content.Children.Add(label);
        var card = new Border
        {
            Width = width,
            Height = height,
            Background = Brush("GlazeGlassBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Child = content,
        };
        var grip = new TextBlock
        {
            Text = "◢",
            FontSize = 14,
            Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
            Width = ResizeGripSize,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3),
        };
        ToolTipService.SetToolTip(grip, "Изменить размер. Перетащите угол или нажмите + / −");
        content.Children.Add(grip);
        var automatic = new Rect(x, y, width, height);
        var placementKey = (_monitorId, window.Handle, window.ProcessId);
        var bounds = _customBounds.TryGetValue(placementKey, out var saved)
            ? ConstrainMove(saved, automatic)
            : automatic;
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            Margin = new Thickness(4, 4, 4, TitleHeight + 4),
            IsHitTestVisible = false,
        };
        content.Children.Insert(0, image);
        var tile = new PreviewTile(index, window.Handle, card, bounds, image);
        tile.ZIndex = _previewOrder.GetValueOrDefault((window.Handle, window.ProcessId));
        Canvas.SetZIndex(card, tile.ZIndex);
        tile.Outline.Color = ((SolidColorBrush)Brush("GlazeBorderBrush")).Color;
        card.BorderBrush = tile.Outline;
        _tiles.Add(tile);
        _cards.Children.Add(card);
        ApplyTileBounds(tile, bounds);
    }

    private void OnPointerTick(DispatcherQueueTimer sender, object args)
    {
        if (_commitHandoff) return;

        var down = OverlayWindow.IsLeftButtonDown();
        var wasDown = _leftDown;
        _leftDown = down;
        if (!OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y))
        {
            if (!down)
            {
                if (_pressed is not null)
                {
                    _pressed = null;
                    SavePlacements();
                    PreviewInteractionCompleted?.Invoke();
                }
            }

            return;
        }

        var clientX = x / _scale;
        var clientY = y / _scale;
        if (down != wasDown)
        {
            var (button, action) = FindDesktopAction(clientX, clientY);
            if (down)
            {
                _desktopActionPressed = button;
            }
            else if (_desktopActionPressed is { } pressedButton)
            {
                _desktopActionPressed = null;
                if (button == pressedButton && action is not null)
                {
                    InvokeDesktopAction(button, action);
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
                RaisePreview(tile);
            }
            var bounds = _resizing
                ? ConstrainResize(new Rect(_pressBounds.X, _pressBounds.Y,
                    ClampDimension(_pressBounds.Width + dx, _width - _pressBounds.X, 110),
                    ClampDimension(_pressBounds.Height + dy, CanvasHeight - _pressBounds.Y, 75)), _pressBounds)
                : ConstrainMove(new Rect(_pressBounds.X + dx, _pressBounds.Y + dy,
                    _pressBounds.Width, _pressBounds.Height), tile.Bounds);
            if (bounds == tile.Bounds)
            {
                return;
            }
            ApplyTileBounds(tile, bounds);
            RefreshPreviewLayers();
            var placementKey = (_monitorId, tile.Handle, _windows[tile.Index].ProcessId);
            _customBounds[placementKey] = bounds;
            _placementsDirty = true;
            return;
        }

        _pressed = null;
        if (_dragging)
        {
            if (!_resizing && CanMovePreviewToDesktop?.Invoke() == true && MovePreviewToDesktop is { } move)
            {
                var (button, _) = FindDesktopAction(clientX, clientY);
                var target = button is not null && _desktopDropTargets.TryGetValue(button, out var desktop)
                    ? desktop : FindTopBarDesktop?.Invoke(_screen.X + x, _screen.Y + y);
                if (target is null && (x <= 16 || x >= _screen.Width - 16))
                    target = VirtualDesktopStrip.AdjacentDesktop(VirtualDesktopStrip.Read(), x <= 16 ? -1 : 1);
                if (target is { } id && move(tile.Index, id))
                {
                    PreviewInteractionCompleted?.Invoke();
                    return;
                }
            }
            SavePlacements();
        }
        else if (wasDown && tile == HitTile(point))
        {
            ItemActivated?.Invoke(tile.Index);
        }
        PreviewInteractionCompleted?.Invoke();
    }

    public PixelRect? GetSelectionBounds(int index)
    {
        var tile = _tiles.FirstOrDefault(candidate => candidate.Index == index);
        return tile is null ? null : new PixelRect(
            _screen.X + Pixels(tile.Bounds.X), _screen.Y + Pixels(CardTop + tile.Bounds.Y),
            Pixels(tile.Bounds.Width), Pixels(tile.Bounds.Height));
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
        var bounds = ConstrainResize(new Rect(previous.X, previous.Y,
            ClampDimension(previous.Width * scale, _width - previous.X, 110),
            ClampDimension(previous.Height * scale, CanvasHeight - previous.Y, 75)), previous);
        ApplyTileBounds(tile, bounds);
        RefreshPreviewLayers();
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
        if (_presenting && !Nullable.Equals(ReadDesktopPanelFootprint(), _desktopPanelFootprint))
        {
            Refresh(_windows, _selectedIndex);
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

    private Rect ConstrainResize(Rect candidate, Rect fallback)
    {
        if (TopBarObstacles().Any(bar => Overlaps(candidate, bar)))
        {
            return fallback;
        }

        if (DockObstacle() is not { } dock || !Overlaps(candidate, dock))
        {
            return candidate;
        }

        var widthAtDock = dock.Left - candidate.X;
        var heightAtDock = dock.Top - candidate.Y;
        if (widthAtDock >= 32 && (heightAtDock < TitleHeight + 16 ||
            widthAtDock * candidate.Height >= heightAtDock * candidate.Width))
        {
            return new Rect(candidate.X, candidate.Y, widthAtDock, candidate.Height);
        }

        return heightAtDock >= TitleHeight + 16
            ? new Rect(candidate.X, candidate.Y, candidate.Width, heightAtDock)
            : fallback;
    }

    private static bool Overlaps(Rect first, Rect second) =>
        first.Left < second.Right && first.Right > second.Left &&
        first.Top < second.Bottom && first.Bottom > second.Top;

    private static double ClampDimension(double value, double available, double minimum)
    {
        available = Math.Max(1, available);
        return Math.Clamp(value, Math.Min(minimum, available), available);
    }

    private static void ApplyTileBounds(PreviewTile tile, Rect bounds)
    {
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
        foreach (var tile in _tiles)
        {
            UpdateThumbnail(tile);
        }
    }

    private void OnPreviewTick()
    {
        if (!_presenting || _commitHandoff || _commitAt != 0) return;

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
        var opacity = ThumbnailOpacity;
        foreach (var tile in _tiles)
        {
            if (tile.Thumbnail is not null) ApplyThumbnailFragments(tile, opacity);
        }
    }

    private void UpdateThumbnail(PreviewTile tile)
    {
        if (!_presenting || _commitHandoff || _commitAt != 0)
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

        var bounds = tile.Bounds;
        var full = thumbnail.GetFittedBounds(new PixelRect(Pixels(bounds.X + 6),
            Pixels(CardTop + bounds.Y + 6), Pixels(bounds.Width - 12), Pixels(bounds.Height - TitleHeight - 8)));
        tile.FullThumbnailBounds = full;
        var fragments = tile.VisibleFragments;
        fragments.Clear();
        fragments.Add(full);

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
                    break;
                }
                tile.ExtraThumbnails.Add(extra);
            }

            if (!tile.ExtraThumbnails[i - 1].UpdateClippedBounds(full, fragments[i], opacity))
            {
                tile.ExtraThumbnails[i - 1].Dispose();
                tile.ExtraThumbnails.RemoveAt(i - 1);
                break;
            }
        }

        for (var i = Math.Max(0, fragments.Count - 1); i < tile.ExtraThumbnails.Count; i++)
        {
            _ = tile.ExtraThumbnails[i].UpdateClippedBounds(full, full, 0);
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
        Pixels(tile.Bounds.X + 6), Pixels(CardTop + tile.Bounds.Y + 6),
        Pixels(tile.Bounds.Width - 12), Pixels(tile.Bounds.Height - TitleHeight - 8), opacity: 0);

    private static void ClearTileThumbnails(PreviewTile tile)
    {
        tile.Thumbnail?.Dispose();
        tile.Thumbnail = null;
        foreach (var extra in tile.ExtraThumbnails) extra.Dispose();
        tile.ExtraThumbnails.Clear();
    }

    private void ShowThumbnailFallback(PreviewTile tile)
    {
        ClearTileThumbnails(tile);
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
            ((Grid)tile.Border.Child).Children.Insert(0, icon);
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

    private sealed class PreviewTile(int index, long handle, Border border, Rect bounds, Image snapshot)
    {
        public int Index { get; } = index;
        public SolidColorBrush Outline { get; } = new();
        public double Selection { get; set; }
        public double SelectionFrom { get; set; }
        public long Handle { get; } = handle;
        public Border Border { get; } = border;
        public Rect Bounds { get; set; } = bounds;
        public DesktopThumbnail? Thumbnail { get; set; }
        public PreviewWindowIdentity Source { get; } = PreviewWindowIdentity.Read((nint)handle);
        public Image Snapshot { get; } = snapshot;
        public WindowPreviewFrame? Frame { get; set; }
        public bool UseSystemThumbnail { get; set; }
        public long RetryAfter { get; set; }
        public long CaptureAfter { get; set; }
        public UIElement? Fallback { get; set; }
        public PixelRect FullThumbnailBounds { get; set; }
        public List<PixelRect> VisibleFragments { get; } = new(8);
        public List<DesktopThumbnail> ExtraThumbnails { get; } = [];
        public int ZIndex { get; set; }
    }

    private static Brush Brush(string key) => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
}
