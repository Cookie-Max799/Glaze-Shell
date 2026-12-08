using System.Globalization;
using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private const int FileSelectorBridgeMs = 550;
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
        Root.AllowDrop = true;
        Root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnFileDragOverDock), true);
        Root.DragLeave += (_, _) => _storageDragOverDock = false;
        Root.AddHandler(UIElement.DropEvent, new DragEventHandler(OnFileDropOnDock), true);
    }

    private void OnFileDragOverDock(object sender, DragEventArgs e)
    {
        _storageDragOverDock = e.DataView.Contains(StandardDataFormats.StorageItems);
        if (!_storageDragOverDock) return;
        // The dock is only a way to bring a destination forward, not a file receiver.
        e.AcceptedOperation = DataPackageOperation.None;
        e.Handled = true;
    }

    private void OnFileDropOnDock(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            e.Handled = true;
        }
        ResetFileDragHover();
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
                _fileSelector = new DockPreviewsWindow(_themes);
                if (_fileSelector.Content is UIElement surface)
                {
                    surface.AllowDrop = true;
                    surface.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnFileDragOverSelector), true);
                    surface.AddHandler(UIElement.DragEnterEvent, new DragEventHandler(OnFileDragOverSelector), true);
                    surface.DragLeave += (_, _) => _storageDragOverFileSelector = false;
                    surface.AddHandler(UIElement.DropEvent, new DragEventHandler(OnFileDropOnDock), true);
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
