using System.Diagnostics;
using GlazeShell.Core.Display;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using Drawing = System.Drawing;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private bool _previewOnly;
    private PointInt32? _floatingPosition;
    private Drawing.Rectangle _visibleBar;
    private FrameworkElement? _dragGrip;
    private Pointer? _dragPointer;
    private PointInt32 _dragPointerOrigin, _dragWindowOrigin;
    private bool _dragMoved;
    private SizeInt32 _dragSizeOrigin;
    private ShelfPreviewSize _miniSize = ShelfPreviewSize.Default;
    private int _miniWebWidth = WidthDips;
    private UiFrameLoop? _miniResizeFrame;
    private ShelfResizeMotion? _miniResizeMotion;
    private ShelfPreviewSize _targetMiniSize;
    private RectInt32 _miniResizeWork;
    private double _miniChromeHeight;
    private long _miniFrameAt;

    private bool IsWebsitePreview => CurrentSlot is { Entry.IsWebsite: true };
    private int ShelfWidthDips => RunningMode ? RunningWidthDips : !_previewOnly ? WidthDips :
        IsWebsitePreview ? _miniWebWidth : _miniSize.Width;
    private int WebFrameInset => (int)Math.Round(Root.Padding.Left + Root.Padding.Right +
        PreviewFrame.Padding.Left + PreviewFrame.Padding.Right +
        PreviewFrame.BorderThickness.Left + PreviewFrame.BorderThickness.Right);
    internal bool IsResizingPreview => _miniResizeMotion is not null;

    internal bool IsPinned { get; private set; }
    internal bool IsDetached => _floatingPosition.HasValue;
    internal event Action? ShelfPlacementChanged;

    private void OnCloseShelf(object sender, RoutedEventArgs e) => ClosePanel();

    private void OnToggleShelfPin(object sender, RoutedEventArgs e)
    {
        IsPinned = !IsPinned;
        var label = IsPinned ? "Открепить панель" : "Закрепить панель";
        AutomationProperties.SetName(ShelfPinButton, label);
        AutomationProperties.SetName(MiniPinButton, label);
        ToolTipService.SetToolTip(ShelfPinButton, label);
        ToolTipService.SetToolTip(MiniPinButton, label);
        ShelfPinGlyph.Glyph = MiniPinGlyph.Glyph = IsPinned ? "\uE77A" : "\uE718";
        ShelfPinButton.Background = MiniPinButton.Background = Color(IsPinned ? "GlazePopoverSelected" : "GlazePopoverElevated");
        ShelfPlacementChanged?.Invoke();
    }

    private void OnResetShelfPosition(object sender, RoutedEventArgs e)
    {
        EndShelfDrag();
        _floatingPosition = null;
        ShelfResetButton.IsEnabled = false;
        ShelfPlacementChanged?.Invoke();
    }

    private void OnEnterPreviewOnly(object sender, RoutedEventArgs e)
    {
        if (CurrentSlot is not null) SetPreviewOnly(true);
    }

    private void OnExitPreviewOnly(object sender, RoutedEventArgs e) => SetPreviewOnly(false);

    private void SetPreviewOnly(bool enabled)
    {
        if (IsFullScreen || enabled == _previewOnly) return;
        EndShelfDrag(commitResize: false);
        _previewOnly = enabled;
        UpdateShelfChrome();
        UpdateWindowSurfaceClip();
        ApplyShelfWidth();
        _adaptiveHeight.RequestMeasure();
    }

    private void UpdateShelfChrome()
    {
        if (CurrentSlot is null || RunningMode) _previewOnly = false;
        var chrome = _previewOnly ? Visibility.Collapsed : Visibility.Visible;
        ShelfHeader.Visibility = chrome;
        ShelfToolbar.Visibility = RunningMode ? Visibility.Collapsed : chrome;
        Subtitle.Visibility = RunningMode || CurrentSlot is not null ? Visibility.Collapsed : chrome;
        MiniHeader.Visibility = _previewOnly && !IsFullScreen ? Visibility.Visible : Visibility.Collapsed;
        PreviewCommands.Visibility = chrome;
        PreviewWindowChoices.Visibility = !_previewOnly && PreviewWindowChoices.Children.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        UpdateShelfFeedback();
        WebsitePersistence.Visibility = !_previewOnly && CurrentSlot is { Entry.IsWebsite: true }
            ? Visibility.Visible : Visibility.Collapsed;
        WebsiteOrigin.Visibility = !_previewOnly && CurrentSlot is { Entry.IsWebsite: true } &&
            !string.IsNullOrEmpty(WebsiteOrigin.Text) ? Visibility.Visible : Visibility.Collapsed;
        PreviewFooter.Visibility = IsFullScreen ? Visibility.Collapsed : Visibility.Visible;
        MiniResizeGrip.Visibility = _previewOnly && !IsFullScreen ? Visibility.Visible : Visibility.Collapsed;
        MiniResetSize.IsEnabled = IsWebsitePreview ? _miniWebWidth != WidthDips : _miniSize != ShelfPreviewSize.Default;
        if (IsFullScreen) return;
        PreviewHost.Height = IsWebsitePreview ? ShelfPreviewSize.WebHeight(ShelfWidthDips - WebFrameInset) :
            _previewOnly ? _miniSize.Height : 204;
    }

    private void UpdateShelfFeedback()
    {
        Feedback.Visibility = !_previewOnly && !string.IsNullOrWhiteSpace(Feedback.Text)
            ? Visibility.Visible : Visibility.Collapsed;
        _adaptiveHeight.RequestMeasure();
    }

    private void OnShelfDragPressed(object sender, PointerRoutedEventArgs e)
    {
        if (RunningMode || !_presented || !IsOpenOrOpening || IsFullScreen || _dragPointer is not null ||
            sender is not FrameworkElement grip || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed ||
            !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y) || !grip.CapturePointer(e.Pointer)) return;

        FinishMiniResize();
        _dragGrip = grip;
        _dragPointer = e.Pointer;
        _dragPointerOrigin = new PointInt32(x, y);
        _dragWindowOrigin = AppWindow.Position;
        _dragSizeOrigin = new SizeInt32(AppWindow.Size.Width, (int)Math.Round(PreviewHost.Height * _previewScale));
        _dragMoved = false;
        e.Handled = true;
    }

    private void OnShelfDragMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointer?.PointerId ||
            !OverlayWindow.TryGetCursorScreenPosition(out var x, out var y)) return;
        var dx = x - _dragPointerOrigin.X;
        var dy = y - _dragPointerOrigin.Y;
        var threshold = 3 * _previewScale;
        if (!_dragMoved && Math.Abs(dx) < threshold && Math.Abs(dy) < threshold) return;

        if (ReferenceEquals(_dragGrip, MiniResizeGrip))
        {
            _dragMoved = true;
            QueueMiniResize(
                (int)Math.Round((_dragSizeOrigin.Width + dx) / _previewScale),
                (int)Math.Round((_dragSizeOrigin.Height + dy) / _previewScale));
            e.Handled = true;
            return;
        }

        var firstMove = !_dragMoved;
        _dragMoved = true;
        _floatingPosition = new PointInt32(_dragWindowOrigin.X + dx, _dragWindowOrigin.Y + dy);
        ShelfResetButton.IsEnabled = true;
        RepositionFloatingShelf();
        if (firstMove) ShelfPlacementChanged?.Invoke();
        e.Handled = true;
    }

    private void OnShelfDragReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != _dragPointer?.PointerId) return;
        OnShelfDragMoved(sender, e);
        EndShelfDrag();
        e.Handled = true;
    }

    private void OnShelfDragEnded(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId == _dragPointer?.PointerId) EndShelfDrag(commitResize: false);
    }

    private void QueueMiniResize(int width, int height, bool absolute = false)
    {
        var startWidth = (int)Math.Round(_dragSizeOrigin.Width / _previewScale);
        var startHeight = (int)Math.Round(_dragSizeOrigin.Height / _previewScale);
        if (_miniResizeMotion is null)
        {
            _adaptiveHeight.Stop();
            _miniResizeWork = ShelfWorkArea().Work;
            var measured = _adaptiveHeight.InitialHeight(_dragSizeOrigin.Width, _dragWindowOrigin.X,
                _dragWindowOrigin.Y, _previewScale);
            _miniChromeHeight = Math.Max(0, measured / _previewScale - PreviewHost.Height);
            _miniResizeMotion = new ShelfResizeMotion(startWidth, startHeight);
            _miniFrameAt = Stopwatch.GetTimestamp();
        }

        var maxWidth = (int)Math.Floor((_miniResizeWork.X + _miniResizeWork.Width - _dragWindowOrigin.X) / _previewScale);
        var maxHeight = (int)Math.Floor((_miniResizeWork.Y + _miniResizeWork.Height - _dragWindowOrigin.Y) /
            _previewScale - _miniChromeHeight - 8);
        _targetMiniSize = IsWebsitePreview
            ? ShelfPreviewSize.FitWebCorner(width, height, absolute ? width : startWidth,
                absolute ? height : startHeight, WebFrameInset, maxWidth, maxHeight)
            : ShelfPreviewSize.Clamp(width, height, maxWidth, maxHeight);
        _miniResizeFrame ??= new UiFrameLoop(DispatcherQueue, ApplyPendingMiniResize, fallbackIntervalMs: 21);
        _miniResizeFrame.Start();
    }

    private void ApplyPendingMiniResize()
    {
        if (_closed || !_presented || _miniResizeMotion is not { } motion)
        {
            FinishMiniResize();
            return;
        }
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_miniFrameAt, now).TotalMilliseconds;
        _miniFrameAt = now;
        var size = motion.Advance(_targetMiniSize, elapsed, _themes.ReduceMotion, out var settled);
        ResizeMini(size);
        if (settled)
        {
            if (_dragPointer is null) FinishMiniResize();
            else _miniResizeFrame?.Stop();
        }
    }

    private void FinishMiniResize()
    {
        if (_miniResizeMotion is null) return;
        _miniResizeMotion = null;
        _miniResizeFrame?.Stop();
        if (!_closed && _presented)
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            if (IsDetached && _visibleBar.IntersectsWith(new Drawing.Rectangle(position.X, position.Y, size.Width, size.Height)))
                RepositionFloatingShelf();
            _adaptiveHeight.Start();
        }
    }

    private void EndShelfDrag(bool commitResize = true)
    {
        var pointer = _dragPointer;
        var grip = _dragGrip;
        _dragPointer = null;
        _dragGrip = null;
        _dragMoved = false;
        if (pointer is not null) grip?.ReleasePointerCapture(pointer);
        if (!commitResize) FinishMiniResize();
        else if (IsResizingPreview) _miniResizeFrame?.Start();
    }

    private void OnResetMiniSize(object sender, RoutedEventArgs e)
    {
        if (!_presented || !_previewOnly || !IsOpenOrOpening) return;
        EndShelfDrag(commitResize: false);
        _dragWindowOrigin = AppWindow.Position;
        _dragSizeOrigin = new SizeInt32(AppWindow.Size.Width, (int)Math.Round(PreviewHost.Height * _previewScale));
        var size = ShelfPreviewSize.Default;
        QueueMiniResize(size.Width, size.Height, absolute: true);
    }

    private void ApplyShelfWidth()
    {
        if (_closed || !_presented || IsFullScreen) return;
        var (work, position) = ShelfWorkArea();
        var width = Math.Clamp((int)Math.Round(ShelfWidthDips * _previewScale), 1, Math.Max(1, work.Width));
        var height = AppWindow.Size.Height;
        var x = Math.Clamp(position.X, work.X, work.X + Math.Max(0, work.Width - width));
        if (width != AppWindow.Size.Width || x != position.X)
        {
            ResizeShelfWindow(new RectInt32(x, position.Y, width, height));
            ShelfPlacementChanged?.Invoke();
        }
    }

    private void ResizeMini(ShelfPreviewSize size)
    {
        var website = IsWebsitePreview;
        if (website) _miniWebWidth = size.Width;
        else _miniSize = size;
        PreviewHost.Height = website ? ShelfPreviewSize.WebHeight(size.Width - WebFrameInset) : size.Height;
        MiniResetSize.IsEnabled = website ? _miniWebWidth != WidthDips : _miniSize != ShelfPreviewSize.Default;
        var origin = _dragWindowOrigin;
        var width = (int)Math.Round(size.Width * _previewScale);
        var height = (int)Math.Ceiling((PreviewHost.Height + _miniChromeHeight) * _previewScale);
        ResizeShelfWindow(new RectInt32(origin.X, origin.Y,
            Math.Clamp(width, 1, Math.Max(1, _miniResizeWork.X + _miniResizeWork.Width - origin.X)),
            Math.Clamp(height, 1, Math.Max(1, _miniResizeWork.Y + _miniResizeWork.Height - origin.Y))));
    }

    private void ResizeShelfWindow(RectInt32 bounds) => _resizeSurface.Resize(bounds, IsFullScreen ? 0 : _previewOnly ? 22 : 18);

    private (RectInt32 Work, PointInt32 Position) ShelfWorkArea()
    {
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
        return (display.WorkArea, AppWindow.Position);
    }

    internal void AnchorUnderBar(int center, int top, int screenLeft, int screenWidth, double scale)
    {
        if (_closed || !_presented || !IsOpenOrOpening || IsFullScreen || IsDetached || IsResizingPreview || screenWidth <= 0) return;
        var width = AppWindow.Size.Width;
        var margin = Math.Min((int)Math.Round(8 * scale), Math.Max(0, screenWidth - width) / 2);
        var x = Math.Clamp(center - width / 2, screenLeft + margin,
            Math.Max(screenLeft + margin, screenLeft + screenWidth - width - margin));
        if (AppWindow.Position is var position && (position.X != x || position.Y != top))
        {
            AppWindow.Move(new PointInt32(x, top));
            _adaptiveHeight.RequestMeasure();
        }
    }

    internal void UpdateVisibleBar(Drawing.Rectangle bar)
    {
        if (_visibleBar == bar) return;
        _visibleBar = bar;
        RepositionFloatingShelf();
    }

    private PointInt32 ResolveShelfPosition(int x, int y, int width, int height)
    {
        if (_floatingPosition is not { } target) return new PointInt32(x, y);
        var monitorPoint = new PointInt32(target.X + width / 2, target.Y + 12);
        var display = DisplayArea.GetFromPoint(monitorPoint, DisplayAreaFallback.Nearest) ?? DisplayArea.Primary;
        var work = display.WorkArea;
        var resolved = ShelfPlacement.Resolve(new Drawing.Point(target.X, target.Y), new Drawing.Size(width, height),
            new Drawing.Rectangle(work.X, work.Y, work.Width, work.Height), _visibleBar, (int)Math.Round(6 * _previewScale));
        return new PointInt32(resolved.X, resolved.Y);
    }

    private void RepositionFloatingShelf()
    {
        if (_closed || !_presented || !IsOpenOrOpening || IsFullScreen || !IsDetached || IsResizingPreview) return;
        var pos = AppWindow.Position;
        var size = AppWindow.Size;
        var resolved = ResolveShelfPosition(pos.X, pos.Y, size.Width, size.Height);
        if (pos.X == resolved.X && pos.Y == resolved.Y) return;
        AppWindow.Move(resolved);
        _adaptiveHeight.RequestMeasure();
    }
}
