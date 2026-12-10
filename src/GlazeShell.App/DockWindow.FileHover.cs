using System.Globalization;
using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private const int FileSelectorBridgeMs = 550;
    private const string RecycleDropCaption = "Переместить в корзину";
    private bool _recycleCaptionVisible;
    private bool _fileDragHoverActive;
    private LayeredDockArtwork? _recycleHint;
    private NativePillCaption? _recycleHintContent;
    private (double Scale, global::Windows.UI.Color Fill, global::Windows.UI.Color Ink)? _recycleHintStyle;
    private PixelRect? _recycleHintBounds;
    private readonly DockFileHover _fileHover = new();
    private readonly DockFileHover _fileCardHover = new();
    private DockPreviewsWindow? _fileSelector;
    private DockItemViewModel? _fileSelectorItem;
    private long _fileSelectorLastInsideAt;
    private bool _storageDragOverFileSelector;
    private bool _storageDragOverDock;
    private bool _storageDragOverArtwork;

    private void OnArtworkFileDragHover(bool active) => _storageDragOverArtwork = active;

    private bool FileDragActive => DesktopFileDrag.IsActive || _storageDragOverDock || _storageDragOverArtwork || _storageDragOverFileSelector;

    private void InitializeFileDragHover()
    {
        DesktopFileDrag.ActiveChanged += OnDesktopFileDragChanged;
        Root.AllowDrop = true;
        Root.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(OnFileDragOverDock), true);
        Root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnFileDragOverDock), true);
        Root.DragLeave += (_, e) =>
        {
            if (_storageDragOverDock && OverlayWindow.IsLeftButtonDown() &&
                OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) && CanRecycleAt((x, y)))
                return;
            _storageDragOverDock = false;
            SetRecycleDropCaption(e, show: false);
        };
        Root.AddHandler(UIElement.DropEvent, new DragEventHandler(OnFileDropOnDock), true);
    }

    private void OnDesktopFileDragChanged(bool active)
    {
        _dockArtwork?.SetInputTransparent(active);
        _lastCursorX = null;
        if (!active) HideRecycleHint();
    }

    private void OnFileDragOverDock(object sender, DragEventArgs e)
    {
        _storageDragOverDock = e.DataView.Contains(StandardDataFormats.StorageItems);
        if (!_storageDragOverDock) return;
        var point = DockScreenPoint(e);
        var recycle = CanRecycleAt(point);
        e.AcceptedOperation = recycle
            ? DataPackageOperation.Copy : DataPackageOperation.None;
        if (recycle) _ = ShowRecycleHint(point);
        SetRecycleDropCaption(e, recycle);
        e.Handled = true;
    }

    private void SetRecycleDropCaption(DragEventArgs e, bool show)
    {
        if (show)
        {
            e.DragUIOverride.IsCaptionVisible = false;
            e.DragUIOverride.IsGlyphVisible = false;
            _recycleCaptionVisible = true;
        }
        else if (_recycleCaptionVisible)
        {
            e.DragUIOverride.Clear();
            _recycleCaptionVisible = false;
        }
    }

    private void UpdateFileDragHoverState(int x, int y, bool cursorAvailable)
    {
        var dragging = OverlayWindow.IsLeftButtonDown() && FileDragActive;
        if (_fileDragHoverActive != dragging)
        {
            _fileDragHoverActive = dragging;
            _lastCursorX = null;
            if (dragging) _dockClicks.Cancel();
        }

        if (cursorAvailable && dragging && CanRecycleAt((x, y)))
            _ = ShowRecycleHint((x, y));
        else
            HideRecycleHint();
    }

    private bool ShowRecycleHint((int X, int Y) point)
    {
        if (_closed || !TryGetRecycleAnchor(point, out var centerX, out var top) ||
            _monitorTarget.Target is not { } monitor) return false;

        var fill = ReadDockPreviewColor("GlazeDockTipFill", _dockTint);
        var ink = ReadDockPreviewColor("GlazeDockTipText", Microsoft.UI.Colors.White);
        var style = (_deviceScale, fill, ink);
        var redraw = _recycleHintStyle != style || _recycleHintContent is null;
        if (redraw)
        {
            _recycleHintContent = NativePillCaption.Create(RecycleDropCaption, _deviceScale,
                new GlazeShell.Core.Theming.GlazeColor(fill.R, fill.G, fill.B),
                new GlazeShell.Core.Theming.GlazeColor(ink.R, ink.G, ink.B));
            _recycleHintStyle = style;
        }
        if (_recycleHintContent is not { } caption) return false;
        var gap = Math.Max(3, (int)Math.Round(7 * _deviceScale));
        var left = Math.Clamp(centerX - caption.Width / 2, monitor.Bounds.X + gap,
            Math.Max(monitor.Bounds.X + gap, monitor.Bounds.X + monitor.Bounds.Width - gap - caption.Width));
        var bounds = new PixelRect(left, Math.Max(monitor.Bounds.Y, top - caption.Height - gap), caption.Width, caption.Height);
        if (!redraw && _recycleHintBounds == bounds) return true;
        var wasVisible = _recycleHintBounds.HasValue;
        _recycleHint ??= new LayeredDockArtwork(_hwnd, clickThrough: true);
        if (!_recycleHint.Present(bounds, caption.Pixels, refreshPixels: redraw || !wasVisible)) return false;
        if (!wasVisible) _recycleHint.RaiseAboveWindows();
        _recycleHintBounds = bounds;
        return true;
    }

    private bool TryGetRecycleAnchor((int X, int Y) point, out int center, out int top)
    {
        center = top = 0;
        if (DragTileAt(point.X, point.Y) is not { IsTrash: true } trash) return false;
        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            if (!ReferenceEquals(ViewModel.Items[index], trash) || TileAt(index) is not { ActualWidth: > 0 } tile) continue;
            var anchor = tile.TransformToVisual(Root).TransformPoint(new Point(tile.ActualWidth / 2, 0));
            center = _appliedPlacement.X + (int)Math.Round(anchor.X * _deviceScale);
            top = _appliedPlacement.Y + (int)Math.Round(anchor.Y * _deviceScale);
            return true;
        }
        return false;
    }

    private void HideRecycleHint()
    {
        if (!_recycleHintBounds.HasValue) return;
        _recycleHint?.Hide();
        _recycleHintBounds = null;
    }

    private void DisposeRecycleHint()
    {
        _recycleHint?.Dispose();
        _recycleHint = null;
        _recycleHintBounds = null;
        _recycleHintContent = null;
    }
    private (int X, int Y) DockScreenPoint(DragEventArgs e)
    {
        var point = e.GetPosition(Root);
        return (_appliedPlacement.X + (int)Math.Round(point.X * _deviceScale),
            _appliedPlacement.Y + (int)Math.Round(point.Y * _deviceScale));
    }

    private bool CanRecycleAt((int X, int Y) point) =>
        !_closed && !_taskViewHidden && !_windowSwitch.Closing && !_windowSwitch.Pending &&
        !_nativeHiddenForHandoff && _contextFlyout is null && _reveal >= 0.9 &&
        DockContainsScreenPoint(point.X, point.Y) && DragTileAt(point.X, point.Y)?.IsTrash == true;

    private async void OnFileDropOnDock(object sender, DragEventArgs e)
    {
        HideRecycleHint();
        ResetFileDragHover();
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        var point = DockScreenPoint(e);
        if (!CanRecycleAt(point)) return;
        SetRecycleDropCaption(e, show: true);
        var visual = CaptureRecycleVisual(point);
        _dockClicks.Cancel();
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.Count == 0 || items.Any(item => string.IsNullOrWhiteSpace(item.Path) ||
                    item is not (StorageFile or StorageFolder))) return;
            if (await RecycleDockItemsAsync(items.Select(item => item.Path).ToArray()))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                PlayRecycleMotion(visual);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: could not read dropped files. {exception}");
        }
        finally { deferral.Complete(); }
    }

    private void OnFileDropOnSelector(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
        }
        ResetFileDragHover();
    }

    private bool OnArtworkFileDrop(int x, int y, IReadOnlyList<string> paths)
    {
        if (!CanRecycleAt((x, y))) return false;
        var visual = CaptureRecycleVisual((x, y));
        _dockClicks.Cancel();
        ResetFileDragHover();
        return DispatcherQueue.TryEnqueue(async () =>
        {
            if (await RecycleDockItemsAsync(paths)) PlayRecycleMotion(visual);
        });
    }

    private async Task<bool> RecycleDockItemsAsync(IReadOnlyList<string> paths)
    {
        try
        {
            return !_closed && await Task.Run(() => ShellRecycleBin.TryMove(_hwnd, paths));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: could not move dropped files into the Recycle Bin. {exception}");
            return false;
        }
    }

    private void ObserveFileDragHover(int x, int y, bool inside)
    {
        if (_closed || _taskViewHidden || _windowSwitch.Closing || _windowSwitch.Pending ||
            _nativeHiddenForHandoff || _contextFlyout is not null ||
            !OverlayWindow.IsLeftButtonDown())
        {
            ResetFileDragHover();
            return;
        }

        var now = Environment.TickCount64;
        var overSelector = _fileSelectorItem is not null && _fileSelector?.Contains(x, y) == true;
        if (overSelector && _fileSelectorItem is { } selectorItem && _fileSelector is { } selector)
        {
            _dockClicks.Cancel();
            // The desktop source is explicit. Explorer drags must still be confirmed
            // by the non-accepting OLE drop-target on this selector, not by the cursor.
            if (DesktopFileDrag.IsActive || _storageDragOverFileSelector)
            {
                _fileSelectorLastInsideAt = now;
                selector.UpdateDragSelector(x, y, now);
                var card = selector.WindowAt(x, y);
                selector.HighlightDragTarget(card?.Id);
                if (_fileCardHover.Observe(card?.Id, now) && card is not null)
                {
                    if (TryFocusFileWindow(selectorItem, card))
                        CloseFileDragSelector(rearm: false);
                    else
                        CloseFileDragSelector(rearm: true);
                }
                return;
            }
        }

        _ = _fileCardHover.Observe(null, now);
        _fileSelector?.HighlightDragTarget(null);
        var target = inside && (DesktopFileDrag.IsActive || _storageDragOverDock || _storageDragOverArtwork) ? DragTileAt(x, y) : null;
        if (target is not { IsFolder: true } && target?.ApplicationId is null) target = null;
        if (_fileSelectorItem is { } openFor)
        {
            if (target?.Key == openFor.Key)
            {
                _fileSelectorLastInsideAt = now;
                return;
            }
            if (now - _fileSelectorLastInsideAt >= FileSelectorBridgeMs)
                CloseFileDragSelector(rearm: true);
        }

        if (target is not null) _dockClicks.Cancel();
        if (_fileHover.Observe(target?.Key, now) && target is not null)
        {
            CloseFileDragSelector(rearm: true);
            ChooseFileDestination(target, x, now);
        }
    }

    private void ChooseFileDestination(DockItemViewModel item, int x, long now)
    {
        if (item.IsFolder)
        {
            _ = OpenFileDropFolderAsync(item);
            return;
        }

        var windows = ViewModel.GetWindows(item);
        if (windows.Count == 1)
        {
            _ = TryFocusFileWindow(item, windows[0]);
            return;
        }
        if (windows.Count < 2 || _monitorTarget.Target is not { } monitor) return;

        try
        {
            if (_fileSelector is null)
            {
                _fileSelector = new DockPreviewsWindow(_themes, _dockPreviewCache);
                if (_fileSelector.Content is UIElement surface)
                {
                    surface.AllowDrop = true;
                    surface.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnFileDragOverSelector), true);
                    surface.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(OnFileDragOverSelector), true);
                    surface.DragLeave += (_, _) => _storageDragOverFileSelector = false;
                    surface.AddHandler(UIElement.DropEvent, new DragEventHandler(OnFileDropOnSelector), true);
                }
            }

            var colors = new DockPreviewColors(
                ReadDockPreviewColor("GlazeDockTipFill", _dockTint),
                ReadDockPreviewColor("GlazeDockTipText", Microsoft.UI.Colors.White),
                ReadDockPreviewColor("GlazeDockSeparator", Microsoft.UI.Colors.Gray),
                ReadDockPreviewColor("GlazeDockIndicator", Microsoft.UI.Colors.White),
                _dockTint, _themes.HighContrast);
            if (!_fileSelector.ShowPreviews(item.Name, windows, monitor,
                    PreviewAnchor(item, x), PreviewDockTop, colors, dragSelector: true))
                return;
            _fileSelectorItem = item;
            _fileSelectorLastInsideAt = now;
            _fileCardHover.Reset();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: could not show file drop windows. {exception}");
            CloseFileDragSelector(rearm: false);
        }
    }

    private void OnFileDragOverSelector(object sender, DragEventArgs e)
    {
        _storageDragOverFileSelector = e.DataView.Contains(StandardDataFormats.StorageItems);
        if (!_storageDragOverFileSelector) return;
        e.AcceptedOperation = DataPackageOperation.None;
        e.Handled = true;
    }

    private bool TryFocusFileWindow(DockItemViewModel item, WindowInfo chosen)
    {
        // Both the app's live membership and the exact handle/process must still
        // match. Never substitute a different window when the card went stale.
        try
        {
            if (chosen.ProcessId <= 0 ||
                !long.TryParse(chosen.Id, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle) ||
                !OverlayWindow.IsLeftButtonDown() ||
                !DockFileHover.MatchesWindow(ViewModel.GetWindows(item), chosen) ||
                !OverlayWindow.IsLeftButtonDown())
                return false;
            return ApplicationActivationService.Activate(
                new SwitchableWindow(handle, chosen.Title, chosen.State == WindowState.Minimized,
                    ProcessId: chosen.ProcessId), restoreMinimized: true, retry: true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: could not focus the chosen drop window. {exception}");
            return false;
        }
    }

    private void CloseFileDragSelector(bool rearm)
    {
        if (rearm && _fileSelectorItem is { } item) _fileHover.Rearm(item.Key);
        _fileSelectorItem = null;
        _storageDragOverFileSelector = false;
        _fileCardHover.Reset();
        _fileSelector?.ClosePreviews(immediate: true);
    }

    private void ResetFileDragHover()
    {
        _storageDragOverDock = false;
        _storageDragOverArtwork = false;
        _fileHover.Reset();
        if (_fileSelectorItem is not null) CloseFileDragSelector(rearm: false);
        _storageDragOverFileSelector = false;
    }

    private void DisposeFileDragSelector()
    {
        DesktopFileDrag.ActiveChanged -= OnDesktopFileDragChanged;
        ResetFileDragHover();
        _fileSelector?.Close();
        _fileSelector = null;
    }
    private DockItemViewModel? DragTileAt(int screenX, int screenY)
    {
        // Lifted artwork is rendered in its own non-activating HWND.
        var owner = GetArtworkOwner(screenX, screenY);
        if (owner > 0 && owner <= _artworkTargets.Count)
            return _artworkTargets[owner - 1].DataContext as DockItemViewModel;

        var point = new Point((screenX - _appliedPlacement.X) / _deviceScale,
            (screenY - _appliedPlacement.Y) / _deviceScale);
        for (var index = ViewModel.Items.Count - 1; index >= 0; index--)
        {
            if (TileAt(index) is not { ActualWidth: > 0, ActualHeight: > 0 } tile) continue;
            var bounds = tile.TransformToVisual(Root)
                .TransformBounds(new Rect(0, 0, tile.ActualWidth, tile.ActualHeight));
            if (bounds.Contains(point)) return tile.DataContext as DockItemViewModel;
        }
        return null;
    }

    private async Task OpenFileDropFolderAsync(DockItemViewModel item)
    {
        try
        {
            await ViewModel.ActivateItemAsync(item, toggleForeground: false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: could not open the file drop destination. {exception}");
        }
    }
}
