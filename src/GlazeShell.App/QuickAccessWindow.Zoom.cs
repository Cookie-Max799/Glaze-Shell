using GlazeShell.Core.Display;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private ShelfPreviewZoom _windowZoom = ShelfPreviewZoom.Fit;
    private readonly CompositeTransform _snapshotZoomTransform = new();
    private Pointer? _panPointer;
    private Point _panPoint;
    private Size _nativeFitSize;
    private long _scaleGestureAt;

    private void InitializeShelfZoom()
    {
        SnapshotImage.RenderTransformOrigin = new Point(0.5, 0.5);
        SnapshotImage.RenderTransform = _snapshotZoomTransform;
        PreviewHost.AddHandler(UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(OnShelfPreviewWheel), handledEventsToo: true);
        PreviewHost.ManipulationMode = ManipulationModes.Scale;
        PreviewHost.AddHandler(UIElement.ManipulationDeltaEvent,
            new ManipulationDeltaEventHandler(OnShelfPinch), handledEventsToo: true);
    }

    private void OnShelfZoomFit(object sender, RoutedEventArgs e)
    {
        ResetWindowPreviewZoom();
        _webPreview?.FitPage();
    }

    private void OnShelfPreviewWheel(object sender, PointerRoutedEventArgs e)
    {
        if (!IsOpenOrOpening || CurrentSlot is null) return;
        var point = e.GetCurrentPoint(PreviewHost);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0 || point.Properties.IsHorizontalMouseWheel) return;

        var modifiers = e.KeyModifiers;
        var ctrl = (modifiers & VirtualKeyModifiers.Control) != 0;
        if (CurrentSlot is { Entry.IsWebsite: true } && !ctrl) return;
        if (ctrl && (modifiers & (VirtualKeyModifiers.Shift | VirtualKeyModifiers.Menu)) != 0)
        {
            if (_webPreview is { } website)
            {
                var step = Math.Clamp(delta / 120d, -4, 4) * 0.12;
                e.Handled = (modifiers & VirtualKeyModifiers.Shift) != 0
                    ? website.PanPage(step, 0)
                    : website.PanPage(0, step);
            }
            return;
        }

        if (ctrl && Environment.TickCount64 - _scaleGestureAt < 100)
        {
            e.Handled = true;
            return;
        }

        ZoomShelfPreview(ShelfPreviewZoom.WheelFactor(delta), point.Position);
        e.Handled = true;
    }

    private void OnShelfPinch(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (!IsOpenOrOpening || CurrentSlot is null || e.IsInertial ||
            !float.IsFinite(e.Delta.Scale) || Math.Abs(e.Delta.Scale - 1) < 0.0001f) return;
        _scaleGestureAt = Environment.TickCount64;
        var position = ReferenceEquals(e.Container, PreviewHost)
            ? e.Position : e.Container?.TransformToVisual(PreviewHost).TransformPoint(e.Position) ?? e.Position;
        ZoomShelfPreview(e.Delta.Scale, position);
        e.Handled = true;
    }

    private void ZoomShelfPreview(double magnification, Point position)
    {
        var focusX = position.X / Math.Max(1, PreviewHost.ActualWidth);
        var focusY = position.Y / Math.Max(1, PreviewHost.ActualHeight);
        if (_webPreview is { } website)
        {
            website.ZoomPage(magnification, focusX, focusY);
            return;
        }

        if (CurrentSlot is not { Entry.IsWebsite: false }) return;
        _windowZoom = _windowZoom.ZoomBy(magnification, focusX, focusY);
        ClampWindowPreviewPan();
        UpdateSnapshotZoom();
    }

    private void OnShelfPanPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_panPointer is not null || _windowZoom.Scale <= 1 || CurrentSlot is not { Entry.IsWebsite: false }) return;
        var point = e.GetCurrentPoint(PreviewHost);
        if (!point.Properties.IsLeftButtonPressed || !PreviewHost.CapturePointer(e.Pointer)) return;
        _panPointer = e.Pointer;
        _panPoint = point.Position;
        e.Handled = true;
    }

    private void OnShelfPanMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_panPointer?.PointerId != e.Pointer.PointerId) return;
        var point = e.GetCurrentPoint(PreviewHost).Position;
        _windowZoom = _windowZoom.Pan((point.X - _panPoint.X) / Math.Max(1, PreviewHost.ActualWidth),
            (point.Y - _panPoint.Y) / Math.Max(1, PreviewHost.ActualHeight));
        _panPoint = point;
        ClampWindowPreviewPan();
        UpdateSnapshotZoom();
        e.Handled = true;
    }

    private void OnShelfPanEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_panPointer?.PointerId == e.Pointer.PointerId) EndWindowPreviewPan();
    }

    private void EndWindowPreviewPan()
    {
        var pointer = _panPointer;
        _panPointer = null;
        if (pointer is not null) PreviewHost.ReleasePointerCapture(pointer);
    }

    private void ResetWindowPreviewZoom()
    {
        EndWindowPreviewPan();
        _scaleGestureAt = 0;
        _windowZoom = ShelfPreviewZoom.Fit;
        _nativeFitSize = default;
        UpdateSnapshotZoom();
    }

    private void ClampWindowPreviewPan()
    {
        var size = _nativeFitSize;
        if (SnapshotImage.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } source)
        {
            var fit = ShelfPreviewFrame.Fit(source.PixelWidth, source.PixelHeight, PreviewHost.ActualWidth, PreviewHost.ActualHeight);
            size = new Size(fit.Width, fit.Height);
        }
        if (size.Width > 0 && size.Height > 0)
            _windowZoom = _windowZoom.Clamp(size.Width, size.Height, PreviewHost.ActualWidth, PreviewHost.ActualHeight);
    }

    private void UpdateSnapshotZoom()
    {
        ClampWindowPreviewPan();
        _snapshotZoomTransform.ScaleX = _snapshotZoomTransform.ScaleY = _windowZoom.Scale;
        _snapshotZoomTransform.TranslateX = _windowZoom.OffsetX * PreviewHost.ActualWidth;
        _snapshotZoomTransform.TranslateY = _windowZoom.OffsetY * PreviewHost.ActualHeight;
    }
}
