using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using global::Windows.UI;
using global::Windows.Foundation;

namespace GlazeShell.App;

public sealed partial class DockWindow
{
    private readonly DockPreviewHover _previewHover = new();
    private readonly DockPreviewFrameCache _dockPreviewCache = new();
    private DockPreviewsWindow? _windowPreviews;
    private string? _previewKey;
    private string? _previewBlockedTile;
    private long _previewSelectionEpoch;
    private bool _previewSelectionPending;
    internal event Action? WindowPreviewInvoked;

    internal bool IsCursorOverWindowPreviews() =>
        OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) &&
        (_windowPreviews?.Contains(x, y) == true || _fileSelector?.Contains(x, y) == true);

    private bool ObserveWindowPreviews(int x, int y, bool overDock)
    {
        if (_previewSelectionPending) return _windowPreviews?.Contains(x, y) == true;
        if (_dockMinimizeAnimating || _taskViewHidden || _windowSwitch.Closing || _windowSwitch.Pending || _nativeHiddenForHandoff ||
            _reveal < 0.9 || _movingWindow != 0 || _contextFlyout is not null || FileDragActive || _fileSelectorItem is not null)
        {
            DismissWindowPreviews(immediate: true);
            return _fileSelector?.Contains(x, y) == true;
        }

        var item = overDock ? DragTileAt(x, y) : null;
        if (_previewBlockedTile is { } blocked)
        {
            if (item?.Key == blocked) return false;
            _previewBlockedTile = null;
        }

        var overPopup = _windowPreviews?.Contains(x, y) == true;
        if (!overPopup && OverlayWindow.IsLeftButtonDown())
        {
            DismissWindowPreviews(immediate: true);
            return false;
        }

        if (item is not { IsRunning: true } || (!item.IsFolder && item.ApplicationId is null))
            item = null;
        var desired = _previewHover.Observe(item?.Key, overPopup, Environment.TickCount64);
        if (desired is null)
        {
            _previewKey = null;
            _windowPreviews?.ClosePreviews();
            return false;
        }

        if (desired != _previewKey && desired == item?.Key && item is not null)
        {
            _previewKey = desired;
            try
            {
                if (_monitorTarget.Target is not { } monitor) return false;
                var windows = ViewModel.GetWindows(item);
                if (windows.Count == 0) return false;

                if (_windowPreviews is null)
                {
                    _windowPreviews = new DockPreviewsWindow(_themes, _dockPreviewCache);
                    _windowPreviews.SelectionPressed += CancelDockPressForPreview;
                    _windowPreviews.Selected += OpenPreviewedWindow;
                    _windowPreviews.CloseRequested += ClosePreviewedWindow;
                }
                var anchor = PreviewAnchor(item, x);
                var colors = new DockPreviewColors(
                    ReadDockPreviewColor("GlazeDockTipFill", _dockTint),
                    ReadDockPreviewColor("GlazeDockTipText", Microsoft.UI.Colors.White),
                    ReadDockPreviewColor("GlazeDockSeparator", Microsoft.UI.Colors.Gray),
                    ReadDockPreviewColor("GlazeDockIndicator", Microsoft.UI.Colors.White),
                    _dockTint, _themes.HighContrast);
                _windowPreviews.ShowPreviews(item.Name, windows, monitor, anchor, PreviewDockTop, colors);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: window preview failed. {exception}");
                DismissWindowPreviews(immediate: true);
            }
        }
        return overPopup;
    }

    private Color ReadDockPreviewColor(string key, Color fallback) =>
        Root.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush ? brush.Color : fallback;

    private int PreviewAnchor(DockItemViewModel item, int fallback)
    {
        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            if (ReferenceEquals(ViewModel.Items[index], item) && TileAt(index) is { ActualWidth: > 0 } tile)
            {
                var point = tile.TransformToVisual(Root).TransformPoint(new Point(tile.ActualWidth / 2, 0));
                return _appliedPlacement.X + (int)Math.Round(point.X * _deviceScale);
            }
        }
        return fallback;
    }

    private void CancelDockPressForPreview()
    {
        _previewSelectionEpoch++;
        _dockClicks.Cancel();
    }

    private async void OpenPreviewedWindow(WindowInfo window, PreviewWindowIdentity identity)
    {
        CancelDockPressForPreview();
        if (_closed || _previewSelectionPending || !identity.Exists || identity.ProcessId != window.ProcessId) return;

        var tile = _previewKey is { } key ? FindPreviewTile(key) : null;
        tile ??= FindGenieTile(window);
        var item = tile?.DataContext as DockItemViewModel;
        var minimized = DesktopThumbnail.IsMinimizedSource(identity.Handle);
        _previewBlockedTile = _previewKey;
        _previewSelectionPending = true;
        BeginDockWindowGesture();
        try
        {
            DismissWindowPreviews(immediate: minimized || _overviewVisible);
            WindowPreviewInvoked?.Invoke();
            await ViewModel.ActivatePreviewWindowAsync(item, window, () => !_closed && identity.Exists,
                tile is null ? null : current => TryAnimateDockOpenAsync(tile, current));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.Dock: preview activation failed. {exception.GetType().Name}");
        }
        finally
        {
            _previewSelectionPending = false;
            EndDockWindowGesture();
        }
    }

    private Border? FindPreviewTile(string key)
    {
        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            if (ViewModel.Items[index].Key == key && TileAt(index) is { IsLoaded: true } tile)
                return tile;
        }
        return null;
    }

    private void ClosePreviewedWindow(WindowInfo window)
    {
        if (ViewModel.ClosePreviewWindow(window)) DismissWindowPreviews(immediate: true);
    }

    private void DismissWindowPreviews(bool immediate)
    {
        _previewHover.Reset();
        _previewKey = null;
        _windowPreviews?.ClosePreviews(immediate);
    }

    private void DisposeWindowPreviews()
    {
        DisposeFileDragSelector();
        if (_windowPreviews is not { } preview) return;
        _windowPreviews = null;
        preview.SelectionPressed -= CancelDockPressForPreview;
        preview.Selected -= OpenPreviewedWindow;
        preview.CloseRequested -= ClosePreviewedWindow;
        preview.Close();
    }
}
