using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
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
    internal event Action? WindowPreviewInvoked;

    internal bool IsCursorOverWindowPreviews() =>
        OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) &&
        (_windowPreviews?.Contains(x, y) == true || _fileSelector?.Contains(x, y) == true);

    private bool ObserveWindowPreviews(int x, int y, bool overDock)
    {
        if (_dockMinimizeAnimating || _taskViewHidden || _windowSwitch.Closing || _windowSwitch.Pending || _nativeHiddenForHandoff ||
            _reveal < 0.9 || _movingWindow != 0 || _contextFlyout is not null || FileDragActive || _fileSelectorItem is not null)
        {
            DismissWindowPreviews(immediate: true);
            return _fileSelector?.Contains(x, y) == true;
        }

        var overPopup = _windowPreviews?.Contains(x, y) == true;
        if (!overPopup && OverlayWindow.IsLeftButtonDown())
        {
            DismissWindowPreviews(immediate: true);
            return false;
        }

        var item = overDock ? DragTileAt(x, y) : null;
        if (item is not { IsRunning: true, ApplicationId: not null, IsStart: false, IsTrash: false, IsFolder: false })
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

    private void OpenPreviewedWindow(WindowInfo window)
    {
        DismissWindowPreviews(immediate: true);
        WindowPreviewInvoked?.Invoke();
        _ = ViewModel.FocusPreviewWindow(window);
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
        preview.Selected -= OpenPreviewedWindow;
        preview.CloseRequested -= ClosePreviewedWindow;
        preview.Close();
    }
}
