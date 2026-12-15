using System.Collections.Specialized;
using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Data.Persistence;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace GlazeShell.App;

public sealed partial class DesktopLayerWindow
{
    private readonly JsonUserDataStore _gridStore;
    private DesktopGridPreferences _grid;
    private DesktopGridPreferences? _undoGrid;
    private Point? _pointerStart;
    private uint _pointerId;
    private ulong _pointerPressTimestamp;
    private bool _gridPointerCaptured;
    private bool _gridMouseGesture;
    private bool _gridMouseReleased;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer _gridMouseWatch = null!;
    private string? _dragKey;
    private bool _dragging;
    private bool _suppressDesktopTap;
    private Dictionary<string, DesktopGridPoint>? _dropPositions;
    private DesktopIconViewModel[] _dragSelection = [];
    private bool _addToMarquee;
    private bool _toggleSelection;
    private DesktopIconViewModel? _pressedIcon;
    private DesktopIconViewModel? _selectionAnchor;
    private string? _lastClickedKey;
    private uint _lastClickTime;
    private Point _lastClickPoint;
    private (nint Handle, uint ProcessId) _blankClickForeground;
    private uint? _lastBlankClickTime;
    private bool _sortQueued;
    private ScrollViewer? _gridScroll;

    private void InitializeGridInteraction()
    {
        InitializeFileDrag();
        _gridMouseWatch = DispatcherQueue.CreateTimer();
        _gridMouseWatch.Interval = TimeSpan.FromMilliseconds(32);
        _gridMouseWatch.Tick += (_, _) => RecoverGridMouseRelease();
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnGridPointerPressed), true);
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnGridPointerMoved), true);
        Root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnGridPointerReleased), true);
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnGridKeyDown), true);
        Root.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnGridPointerCanceled), true);
        Root.PointerCaptureLost += (_, e) =>
        {
            if (_nativeFileDrag || !ReferenceEquals(e.OriginalSource, Root) ||
                _pointerStart is null || e.Pointer.PointerId != _pointerId) return;
            _gridPointerCaptured = false;
            if (!_gridMouseGesture) CancelGridInteraction();
        };
        Root.PointerExited += (_, e) =>
        {
            if (!_nativeFileDrag && !_gridMouseGesture && !_gridPointerCaptured && ReferenceEquals(e.OriginalSource, Root) &&
                _pointerStart is not null && e.Pointer.PointerId == _pointerId)
                CancelGridInteraction();
        };
        IconsHost.SizeChanged += (_, _) => ConfigureGrid();
        ViewModel.Icons.CollectionChanged += OnDesktopItemsChanged;
        IconsHost.Loaded += (_, _) =>
        {
            ConfigureGrid();
            QueueDesktopSort();
        };
    }

    private void OnGridKeyDown(object sender, KeyRoutedEventArgs e) => HandleGridShortcut(e);

    private void OnDesktopItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_applyingSort) QueueDesktopSort();
    }

    private void QueueDesktopSort()
    {
        if (_sortQueued || !_grid.AutoArrange || _grid.Sort == DesktopGridSort.Layout) return;
        _sortQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _sortQueued = false;
            if (!_closed && _grid.AutoArrange && _grid.Sort != DesktopGridSort.Layout)
                _ = SortDesktopAsync(_grid.Sort, remember: false);
        });
    }

    private void ConfigureGrid()
    {
        IconsHost.Visibility = _grid.ShowIcons ? Visibility.Visible : Visibility.Collapsed;
        if (IconsHost.ItemsPanelRoot is DesktopTilePanel panel)
        {
            if (_gridScroll is null)
            {
                for (DependencyObject? element = panel; element is not null; element = VisualTreeHelper.GetParent(element))
                {
                    if (element is not ScrollViewer scroll) continue;
                    _gridScroll = scroll;
                    scroll.ViewChanged += (_, _) => panel.UpdateViewport(scroll.VerticalOffset);
                    break;
                }
            }
            panel.LoadIcon = ViewModel.LoadIcon;
            panel.UpdateLabel = UpdateDesktopLabel;
            panel.Configure(_grid, new Size(IconsHost.ActualWidth, IconsHost.ActualHeight), DockExclusion());
        }
    }

    private void ChangeGrid(DesktopGridPreferences preferences, bool remember = true)
    {
        if (remember) _undoGrid = _grid;
        _grid = preferences.Normalize();
        if (_monitorTarget.Target is { } monitor)
            ViewModel.SetIconScale(_grid.IconSize, monitor.ScaleFactor);
        foreach (var icon in ViewModel.Icons)
        {
            icon.IconSlotSize = _grid.IconSize + 10;
        }
        UpdateGridInsets();
        QueueDesktopSort();

        try
        {
            _gridStore.SaveDesktopGrid(_grid);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PersistenceException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.DesktopLayer: saving the grid failed. {exception}");
        }
    }

    private void UndoGrid()
    {
        if (_undoGrid is not { } previous)
        {
            return;
        }
        _undoGrid = null;
        ChangeGrid(previous, remember: false);
        _ = SortDesktopAsync(previous.Sort, remember: false);
    }

    private void OnGridPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pointer = e.GetCurrentPoint(Root);
        if (_nativeFileDrag || !pointer.Properties.IsLeftButtonPressed) return;
        if (_pointerStart is not null)
        {
            if (pointer.Timestamp == _pointerPressTimestamp ||
                e.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
                pointer.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            CancelGridInteraction();
        }
        _suppressDesktopTap = false;
        if (_desktopDialog is not null || _contextFlyout?.IsOpen == true ||
            IconsHost.ItemsPanelRoot is not DesktopTilePanel panel)
        {
            return;
        }

        var hit = FindDesktopIcon(e.OriginalSource as DependencyObject, out var scrollbar);
        if (scrollbar)
        {
            return;
        }

        var start = e.GetCurrentPoint(panel).Position;
        var selection = IconsHost.SelectedItems.OfType<DesktopIconViewModel>().ToArray();
        var icon = (sender as FrameworkElement)?.DataContext as DesktopIconViewModel ?? hit;
        var control = KeyIsDown(VirtualKey.Control);
        var extend = control || KeyIsDown(VirtualKey.Shift);
        (nint Handle, uint ProcessId) foregroundAtPress = default;
        if (icon is null && IsPointerOnDesktop() && OverlayWindow.TryGetForegroundWindow(out var foreground, out var processId))
            foregroundAtPress = (foreground, processId);
        if (icon is null && !extend) ClearDesktopSelection();
        _gridPointerCaptured = Root.CapturePointer(e.Pointer);
        e.Handled = true;
        _pressedIcon = icon;
        _blankClickForeground = foregroundAtPress;
        _suppressDesktopTap = true;
        _pointerStart = start;
        _pointerId = e.Pointer.PointerId;
        _pointerPressTimestamp = pointer.Timestamp;
        _gridMouseGesture = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (_gridMouseGesture) _gridMouseWatch.Start();
        _dragKey = icon is null ? null : DesktopTilePanel.Key(icon);
        _toggleSelection = control;
        _addToMarquee = extend;
        _dragSelection = selection;
        if (icon is not null && !_dragSelection.Contains(icon))
        {
            _dragSelection = [icon];
        }

    }

    private static DesktopIconViewModel? FindDesktopIcon(DependencyObject? source, out bool scrollbar)
    {
        scrollbar = false;
        for (var element = source; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is GridViewItem { Content: DesktopIconViewModel icon })
            {
                return icon;
            }
            if (element is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar)
            {
                scrollbar = true;
                break;
            }
        }
        return null;
    }

    private void OnGridPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_nativeFileDrag || _pointerStart is null || e.Pointer.PointerId != _pointerId) return;
        var pointer = e.GetCurrentPoint(Root);
        if (!pointer.Properties.IsLeftButtonPressed)
        {
            CancelGridInteraction();
            return;
        }
        if (IconsHost.ItemsPanelRoot is not DesktopTilePanel panel) return;

        var overAnotherWindow = OverlayWindow.IsPointerOverAnotherWindow(_hwnd);
        if (!overAnotherWindow)
        {
            _fileDragAttempted = false;
            if (_gridMouseGesture && !_gridPointerCaptured) _gridPointerCaptured = Root.CapturePointer(e.Pointer);
        }

        var point = e.GetCurrentPoint(panel).Position;
        if (!UpdateGridDrag(panel, point)) return;

        // A layout move stays local. A file is offered to Windows only after entering a receiver.
        var overGroup = _dragging && Application.Current is App app && app.IsPointerOverDockGroup();
        if (_dragging && (overGroup || (_pressedIcon?.IsDesktopFile == true && overAnotherWindow)))
            _ = TryStartFileDrag(pointer, overGroup);
        e.Handled = true;
    }

    private bool UpdateGridDrag(DesktopTilePanel panel, Point point)
    {
        if (_pointerStart is not { } start || panel.Geometry is not { } geometry) return false;
        var dx = point.X - start.X;
        var dy = point.Y - start.Y;
        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < 7)
        {
            return false;
        }
        if (!_dragging)
        {
            _dragging = true;
            _suppressDesktopTap = true;
        }

        if (_dragKey is null)
        {
            var marquee = new Rect(Math.Min(start.X, point.X), Math.Min(start.Y, point.Y), Math.Abs(dx), Math.Abs(dy));
            ShowGridGuide(panel, marquee);
            foreach (var icon in ViewModel.Icons)
            {
                if (!panel.Positions.TryGetValue(DesktopTilePanel.Key(icon), out var position)) continue;
                var selected = (_addToMarquee && _dragSelection.Contains(icon)) ||
                    position.X < marquee.Right && position.X + geometry.TileWidth > marquee.Left &&
                    position.Y < marquee.Bottom && position.Y + geometry.TileHeight > marquee.Top;
                var alreadySelected = IconsHost.SelectedItems.Contains(icon);
                if (selected && !alreadySelected) IconsHost.SelectedItems.Add(icon);
                else if (!selected && alreadySelected) IconsHost.SelectedItems.Remove(icon);
            }
            return true;
        }

        var moving = _dragSelection.Select(DesktopTilePanel.Key).ToHashSet(StringComparer.Ordinal);
        var preview = new Dictionary<string, DesktopGridPoint>(panel.Positions, StringComparer.Ordinal);
        var stationary = panel.Positions.Where(pair => !moving.Contains(pair.Key)).Select(pair => pair.Value).ToArray();
        var occupied = _grid.Snap ? stationary.Select(geometry.Cell).ToHashSet() : null;
        var selectedPositions = moving.Where(panel.Positions.ContainsKey).Select(key => panel.Positions[key]).ToArray();
        if (selectedPositions.Length == 0) return true;
        dx = Math.Clamp(dx, -selectedPositions.Min(p => p.X),
            Math.Max(0, geometry.Width - geometry.TileWidth - selectedPositions.Max(p => p.X)));
        dy = Math.Clamp(dy, -selectedPositions.Min(p => p.Y),
            Math.Max(0, geometry.Height - geometry.TileHeight - selectedPositions.Max(p => p.Y)));
        if (occupied is null)
        {
            var offset = geometry.FindFreeOffset(new DesktopGridPoint(dx, dy), selectedPositions, stationary);
            if (offset is not { } free)
            {
                _dropPositions = null;
                DragGuide.Visibility = Visibility.Collapsed;
                return true;
            }
            dx = free.X;
            dy = free.Y;
        }
        foreach (var (key, original) in panel.Positions)
        {
            if (!moving.Contains(key)) continue;
            var wanted = new DesktopGridPoint(original.X + dx, original.Y + dy);
            if (occupied is not null)
            {
                preview[key] = geometry.Reserve(wanted, occupied);
                continue;
            }
            preview[key] = wanted;
        }

        _dropPositions = preview;
        if (preview.TryGetValue(_dragKey, out var target))
        {
            ShowGridGuide(panel, new Rect(target.X, target.Y, geometry.TileWidth, geometry.TileHeight));
        }
        return true;
    }

    private void ShowGridGuide(DesktopTilePanel panel, Rect bounds)
    {
        var rect = panel.TransformToVisual(InteractionOverlay).TransformBounds(bounds);
        var viewport = IconsHost.TransformToVisual(InteractionOverlay)
            .TransformBounds(new Rect(0, 0, IconsHost.ActualWidth, IconsHost.ActualHeight));
        rect.Intersect(viewport);
        DragGuide.Width = rect.IsEmpty ? 0 : rect.Width;
        DragGuide.Height = rect.IsEmpty ? 0 : rect.Height;
        Canvas.SetLeft(DragGuide, rect.IsEmpty ? 0 : rect.X);
        Canvas.SetTop(DragGuide, rect.IsEmpty ? 0 : rect.Y);
        DragGuide.Visibility = Visibility.Visible;
    }

    private void OnGridPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_nativeFileDrag || _pointerStart is null || e.Pointer.PointerId != _pointerId)
        {
            return;
        }
        e.Handled = true;
        DesktopIconViewModel? launch = null;
        var clickedIcon = _pressedIcon is not null;
        try
        {
            if (IconsHost.ItemsPanelRoot is DesktopTilePanel panel)
                _ = UpdateGridDrag(panel, e.GetCurrentPoint(panel).Position);
            if (_dragging)
            {
                _lastClickedKey = null;
                if (!OverlayWindow.IsPointerOverAnotherWindow(_hwnd))
                {
                    if (IconsHost.ItemsPanelRoot is DesktopTilePanel { Geometry: { } geometry })
                        CommitGridPositions(geometry);
                    if (_pressedIcon is { } icon && IconsHost.ContainerFromItem(icon) is FrameworkElement tile)
                        _ = tile.Focus(FocusState.Pointer);
                }
            }
            else
            {
                launch = ApplyGridClick(e.GetCurrentPoint(Root));
            }
        }
        finally
        {
            ResetGridInteraction();
            Root.ReleasePointerCapture(e.Pointer);
        }
        if (clickedIcon) PlaceAtDesktopLevel();
        if (launch is not null) _ = ActivateIconAsync(launch);
    }

    private void CommitGridPositions(DesktopGridGeometry geometry)
    {
        if (_dropPositions is not { } placements) return;
        var moving = _dragSelection.Select(DesktopTilePanel.Key).ToHashSet(StringComparer.Ordinal);
        var changed = placements.Where(p => !_grid.Snap || _grid.AutoArrange || moving.Contains(p.Key))
            .ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        ChangeGrid(_grid with
        {
            AutoArrange = false,
            Placements = _grid.Placements.Where(p => !changed.ContainsKey(p.Key))
                .Concat(changed.Select(p => geometry.SavePlacement(p.Key, p.Value, _grid.Snap))).ToArray(),
        });
    }

    private DesktopIconViewModel? ApplyGridClick(PointerPoint pointer)
    {
        if (_pressedIcon is not { } icon)
        {
            if (!_addToMarquee) ClearDesktopSelection();
            _lastClickedKey = null;
            if (!_addToMarquee && pointer.PointerDeviceType == PointerDeviceType.Mouse &&
                _gridPointerCaptured && IsPointerOnDesktop() && !OverlayWindow.IsLeftButtonDown())
                MinimizeForBlankClick(_blankClickForeground);
            return null;
        }

        var end = ViewModel.Icons.IndexOf(icon);
        if (end < 0) return null;
        var container = IconsHost.ContainerFromItem(icon) as FrameworkElement;
        var shiftRange = _addToMarquee && !_toggleSelection && _selectionAnchor is { } anchor
            ? ViewModel.Icons.IndexOf(anchor) : -1;
        if (shiftRange >= 0)
        {
            IconsHost.SelectedItems.Clear();
            for (var index = Math.Min(end, shiftRange); index <= Math.Max(end, shiftRange); index++)
                IconsHost.SelectedItems.Add(ViewModel.Icons[index]);
        }
        else if (_toggleSelection)
        {
            if (IconsHost.SelectedItems.Contains(icon)) IconsHost.SelectedItems.Remove(icon);
            else IconsHost.SelectedItems.Add(icon);
            _selectionAnchor = icon;
        }
        else
        {
            IconsHost.SelectedItems.Clear();
            IconsHost.SelectedItems.Add(icon);
            _selectionAnchor = icon;
        }
        // An intentional icon selection can own keyboard shortcuts. Empty
        // desktop clicks above do not take focus from an open application.
        if (container is not null)
        {
            if (!OverlayWindow.IsActiveWindow(_hwnd))
                _ = OverlayWindow.ActivateForInput(_hwnd, focusTarget: false);
            _ = container.Focus(FocusState.Pointer);
        }

        var key = DesktopTilePanel.Key(icon);
        var time = unchecked((uint)Environment.TickCount);
        var point = pointer.Position;
        if (!_addToMarquee && key == _lastClickedKey &&
            unchecked(time - _lastClickTime) <= OverlayWindow.DoubleClickTime &&
            Math.Abs(point.X - _lastClickPoint.X) <= 5 && Math.Abs(point.Y - _lastClickPoint.Y) <= 5)
        {
            _lastClickedKey = null;
            return icon;
        }
        _lastClickedKey = _addToMarquee ? null : key;
        _lastClickTime = time;
        _lastClickPoint = point;
        return null;
    }

    private void ClearDesktopSelection()
    {
        IconsHost.SelectedItems.Clear();
        _selectionAnchor = null;
        _lastClickedKey = null;

        if (IconsHost.ItemsPanelRoot is Panel panel)
        {
            foreach (var tile in panel.Children.OfType<GridViewItem>())
                _ = VisualStateManager.GoToState(tile, "Normal", false);
        }

        if (OverlayWindow.IsActiveWindow(_hwnd) && Root.XamlRoot is { } xamlRoot &&
            FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focus &&
            FindDesktopIcon(focus, out _) is not null)
        {
            _ = IconsHost.Focus(FocusState.Pointer);
        }
    }

    private bool IsPointerOnDesktop() =>
        OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) &&
        OverlayWindow.WindowAtScreenPoint(x, y) == _hwnd;

    private void MinimizeForBlankClick((nint Handle, uint ProcessId) foreground)
    {
        if (foreground.Handle == 0) return;
        var now = unchecked((uint)Environment.TickCount);
        if (_lastBlankClickTime is { } last && unchecked(now - last) <= OverlayWindow.DoubleClickTime)
            return; // A double-click must not minimize the next application.

        if (DesktopActions.TryMinimizeForegroundApplication(foreground.Handle, foreground.ProcessId))
            _lastBlankClickTime = now;
    }

    private void OnGridPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_nativeFileDrag && _pointerStart is not null && e.Pointer.PointerId == _pointerId) CancelGridInteraction();
    }

    private void CancelGridInteraction()
    {
        if (_pointerStart is null) return;
        ResetGridInteraction();
        _suppressDesktopTap = false;
        Root.ReleasePointerCaptures();
    }

    private void RecoverGridMouseRelease()
    {
        if (_closed || !_gridMouseGesture || _pointerStart is null)
        {
            _gridMouseWatch.Stop();
            return;
        }

        if (_nativeFileDrag || OverlayWindow.IsLeftButtonDown())
        {
            _gridMouseReleased = false;
            return;
        }

        // Let the normal WinUI release win. Only recover a genuinely missing release.
        if (!_gridMouseReleased)
        {
            _gridMouseReleased = true;
            return;
        }

        try
        {
            if (_dragging && _dragKey is not null && !OverlayWindow.IsPointerOverAnotherWindow(_hwnd) &&
                OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y) &&
                IconsHost.ItemsPanelRoot is DesktopTilePanel { Geometry: { } geometry } panel)
            {
                var scale = Root.XamlRoot?.RasterizationScale ?? 1;
                var point = new Point(x / scale, y / scale);
                if (new Rect(0, 0, Root.ActualWidth, Root.ActualHeight).Contains(point))
                {
                    _ = UpdateGridDrag(panel, Root.TransformToVisual(panel).TransformPoint(point));
                    CommitGridPositions(geometry);
                }
            }
        }
        finally
        {
            CancelGridInteraction();
            PlaceAtDesktopLevel();
        }
    }

    private void ResetGridInteraction()
    {
        _gridMouseWatch.Stop();
        _gridMouseGesture = false;
        _gridMouseReleased = false;
        _fileDragAttempted = false;
        _pointerStart = null;
        _gridPointerCaptured = false;
        _dragging = false;
        _dragKey = null;
        _dropPositions = null;
        _dragSelection = [];
        _pressedIcon = null;
        _blankClickForeground = default;
        DragGuide.Visibility = Visibility.Collapsed;
    }

    private static bool KeyIsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
}
