using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using DrawingRect = System.Drawing.Rectangle;
using DrawingRectF = System.Drawing.RectangleF;

namespace GlazeShell.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The Window.Closed handler releases native artwork.")]
public sealed partial class DockWindow
{
    private readonly HashSet<FrameworkElement> _raisedDockTiles = [];
    private readonly ConditionalWeakTable<WriteableBitmap, DockArtwork> _dockIconPixels = new();
    private readonly ConditionalWeakTable<FrameworkElement, CapturedDockArtwork> _fallbackArtwork = new();
    private readonly HashSet<FrameworkElement> _capturingArtwork = [];
    private readonly List<(Border Tile, DrawingRect Bounds)> _artworkTargets = [];
    private readonly HashSet<FrameworkElement> _mirroredArtwork = [];
    private readonly HashSet<FrameworkElement> _frameMirrors = [];
    private DrawingRect _artworkInputViewport;
    private LayeredDockArtwork? _dockArtwork;
    private byte[] _dockArtworkCanvas = [];
    private int _artworkWidth;
    private int _artworkHeight;
    private bool _artworkShown;
    private (DrawingRect Glass, int Radius)? _appliedGlass;

    private int DockGlassTop => Math.Clamp(
        (int)Math.Round(DockSilhouette.GlassInsetDips * _layoutScale * _deviceScale), 0, Math.Max(0, _dockHeight - 1));

    private DrawingRect DockGlassRect => new(0, DockGlassTop, _dockWidth, _dockHeight - DockGlassTop);

    private int ArtworkSideReserve => Math.Max(1, (int)Math.Ceiling(TileSize * 0.6 * _layoutScale * _deviceScale));
    private int ArtworkTopReserve => Math.Max(1, (int)Math.Ceiling(10 * _layoutScale * _deviceScale));

    private int DockGlassRadius
    {
        get
        {
            var glass = DockGlassRect;
            return Math.Clamp((int)Math.Round(PillRadius * _layoutScale * _deviceScale),
                0, Math.Max(0, Math.Min(glass.Width, glass.Height) / 2));
        }
    }

    private void RefreshDockRegion()
    {
        var glass = DockGlassRect;
        if (_closed || _hwnd == 0 || glass.Width <= 0 || glass.Height <= 0) return;

        var radius = DockGlassRadius;
        if (_appliedGlass != (glass, radius) && OverlayWindow.ApplyTopRoundedRegion(_hwnd,
                new PixelRect(glass.X, glass.Y, glass.Width, glass.Height), radius))
        {
            _appliedGlass = (glass, radius);
        }

        RefreshDockArtwork(glass);
    }

    private void RefreshDockArtwork(DrawingRect glass)
    {
        if (_closed || _nativeHiddenForHandoff || _reveal <= 0.001 ||
            _raisedDockTiles.Count == 0 && _bouncingTile is null ||
            !DockScroll.IsLoaded || DockScroll.ActualWidth <= 0)
        {
            HideDockArtwork();
            return;
        }

        var side = ArtworkSideReserve;
        var topReserve = ArtworkTopReserve;
        var width = glass.Width + 2 * side;
        var height = glass.Bottom + topReserve;
        if (height <= 0) return;
        if (width != _artworkWidth || height != _artworkHeight)
        {
            _dockArtworkCanvas = new byte[checked(width * height * 4)];
            _artworkWidth = width;
            _artworkHeight = height;
        }
        else
        {
            Array.Clear(_dockArtworkCanvas);
        }
        _artworkTargets.Clear();
        _frameMirrors.Clear();
        _artworkInputViewport = ToPixelRect(DockScroll.TransformToVisual(Root).TransformBounds(
            new Rect(0, 0, DockScroll.ActualWidth, DockScroll.ActualHeight)));
        var viewport = DockScroll.ScrollableWidth > 0.5
            ? DrawingRect.FromLTRB(_artworkInputViewport.Left + side, 0, _artworkInputViewport.Right + side, height)
            : new DrawingRect(0, 0, width, height);

        foreach (var candidate in VisibleMovingTiles())
        {
            if (candidate is not Border { IsLoaded: true, Child: Grid content } tile) continue;
            foreach (var child in content.Children)
            {
                if (child is Image { Name: "ApplicationIcon", Visibility: Visibility.Visible,
                        Source: WriteableBitmap image } icon)
                {
                    var artwork = _dockIconPixels.GetValue(image, ReadArtwork);
                    RenderDockArtwork(tile, icon, artwork, viewport, side, topReserve);
                }
                else if (child is FrameworkElement element && NeedsArtworkCapture(element))
                {
                    if (TryGetCapturedArtwork(element, out var saved))
                        RenderDockArtwork(tile, element, saved, viewport, side, topReserve);
                    else
                        QueueFallbackArtwork(element);
                }
            }
        }

        if (_artworkTargets.Count == 0)
        {
            HideDockArtwork();
            return;
        }

        if (_dockArtwork is null)
        {
            _dockArtwork = new LayeredDockArtwork(_hwnd);
            _dockArtwork.PointerMessage += OnDockArtworkPointer;
            _dockArtwork.PassThroughAt = PassDockArtworkInputThrough;
        }
        _artworkShown = _dockArtwork.Present(
            new PixelRect(_appliedPlacement.X - side, _appliedPlacement.Y - topReserve, width, height), _dockArtworkCanvas);
        if (!_artworkShown)
        {
            HideDockArtwork();
            return;
        }

        foreach (var element in _mirroredArtwork)
            if (!_frameMirrors.Contains(element)) element.Opacity = 1;
        _mirroredArtwork.Clear();
        foreach (var element in _frameMirrors)
        {
            if (element.Opacity != 0) element.Opacity = 0;
            _mirroredArtwork.Add(element);
        }
    }

    private void RenderDockArtwork(Border tile, FrameworkElement element, DockArtwork artwork,
        DrawingRect viewport, int side, int topReserve)
    {
        var area = element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var scale = Math.Min(area.Width / artwork.Width, area.Height / artwork.Height);
        var width = artwork.Width * scale;
        var height = artwork.Height * scale;
        var bounds = new DrawingRectF((float)((area.X + (area.Width - width) / 2) * _deviceScale + side),
            (float)((area.Y + (area.Height - height) / 2) * _deviceScale + topReserve),
            (float)(width * _deviceScale), (float)(height * _deviceScale));
        if (DockArtworkBlend.Render(_dockArtworkCanvas, _artworkWidth, bounds, viewport,
            default, 0, artwork.Pixels, artwork.Width, artwork.Height, tile.Opacity, paintInsideGlass: true))
        {
            _frameMirrors.Add(element);
            var pixelBounds = DrawingRect.FromLTRB((int)Math.Floor(bounds.Left), (int)Math.Floor(bounds.Top),
                (int)Math.Ceiling(bounds.Right), (int)Math.Ceiling(bounds.Bottom));
            pixelBounds = DrawingRect.Intersect(pixelBounds, viewport);
            pixelBounds.Offset(-side, -topReserve);
            _artworkTargets.Add((tile, pixelBounds));
        }
    }

    private void WarmFallbackArtwork()
    {
        foreach (var index in Enumerable.Range(0, ViewModel.Items.Count))
        {
            if (TileAt(index)?.Child is not Grid grid) continue;
            foreach (var child in grid.Children)
            {
                if (child is FrameworkElement element && NeedsArtworkCapture(element) &&
                    !TryGetCapturedArtwork(element, out _))
                {
                    QueueFallbackArtwork(element);
                }
            }
        }
    }

    private static bool NeedsArtworkCapture(FrameworkElement element) => element is
        Border { Name: "FallbackPlate", Visibility: Visibility.Visible } or
        Image { Name: "ApplicationIcon", Visibility: Visibility.Visible, Source: not null and not WriteableBitmap };

    private static object? ArtworkIdentity(FrameworkElement element) =>
        element is Image image ? image.Source : element.DataContext;

    private bool TryGetCapturedArtwork(FrameworkElement element,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DockArtwork? artwork)
    {
        artwork = _fallbackArtwork.TryGetValue(element, out var cached) &&
            ReferenceEquals(cached.Source, ArtworkIdentity(element)) ? cached.Image : null;
        return artwork is not null;
    }

    private void QueueFallbackArtwork(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0 || !_capturingArtwork.Add(element)) return;
        var source = ArtworkIdentity(element);
        if (element.Opacity != 0)
        {
            _ = CaptureFallbackArtworkAsync(element, source);
        }
        else if (!DispatcherQueue.TryEnqueue(() => _ = CaptureFallbackArtworkAsync(element, source)))
        {
            _capturingArtwork.Remove(element);
        }
    }

    private async Task CaptureFallbackArtworkAsync(FrameworkElement element, object? source)
    {
        try
        {
            var bitmap = new RenderTargetBitmap();
            var width = Math.Max(32, (int)Math.Ceiling(element.ActualWidth * _deviceScale * 1.5));
            var height = Math.Max(32, (int)Math.Ceiling(element.ActualHeight * _deviceScale * 1.5));
            await bitmap.RenderAsync(element, width, height);
            if (_closed || !element.IsLoaded || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0) return;
            var buffer = (await bitmap.GetPixelsAsync()).ToArray();
            if (_closed || !element.IsLoaded || !ReferenceEquals(ArtworkIdentity(element), source) ||
                !HasArtworkPixels(buffer))
            {
                return;
            }
            _fallbackArtwork.Remove(element);
            _fallbackArtwork.Add(element, new CapturedDockArtwork(source,
                new DockArtwork(bitmap.PixelWidth, bitmap.PixelHeight, buffer)));
            if (_raisedDockTiles.Count > 0) RefreshDockRegion();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Dock: fallback artwork could not be captured. {exception}");
        }
        finally
        {
            _capturingArtwork.Remove(element);
        }
    }

    private static bool HasArtworkPixels(byte[] buffer)
    {
        for (var i = 3; i < buffer.Length; i += 4)
        {
            if (buffer[i] != 0) return true;
        }
        return false;
    }

    private static DockArtwork ReadArtwork(WriteableBitmap image)
    {
        var buffer = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        using var stream = image.PixelBuffer.AsStream();
        stream.ReadExactly(buffer);
        return new DockArtwork(image.PixelWidth, image.PixelHeight, buffer);
    }

    private IEnumerable<FrameworkElement> VisibleMovingTiles()
    {
        foreach (var tile in _raisedDockTiles) yield return tile;
        if (_bouncingTile is { } bounce && !_raisedDockTiles.Contains(bounce)) yield return bounce;
    }

    private void HideDockArtwork()
    {
        _dockArtwork?.Hide();
        _artworkShown = false;
        _artworkTargets.Clear();
        foreach (var element in _mirroredArtwork) element.Opacity = 1;
        _mirroredArtwork.Clear();
        _frameMirrors.Clear();
    }

    private void DisposeDockArtwork()
    {
        HideDockArtwork();
        _dockArtwork?.Dispose();
        _dockArtwork = null;
    }

    private void OnDockArtworkPointer(int screenX, int screenY, uint message, int scrollDelta)
    {
        if (_closed) return;
        var x = screenX - _appliedPlacement.X;
        var y = screenY - _appliedPlacement.Y;
        if (message == 0x020A)
        {
            _ = DispatcherQueue.TryEnqueue(() => ScrollDockBy(scrollDelta));
            return;
        }
        for (var i = _artworkTargets.Count - 1; i >= 0; i--)
        {
            var (tile, bounds) = _artworkTargets[i];
            if (!bounds.Contains(x, y) || tile.DataContext is not DockItemViewModel item) continue;
            _ = DispatcherQueue.TryEnqueue(async () =>
            {
                if (_closed || !tile.IsLoaded || !ReferenceEquals(tile.DataContext, item)) return;
                if (message == 0x0202) await ActivateTileAsync(tile, item);
                else ShowTileContext(tile, item, new Point(tile.ActualWidth / 2, 0));
            });
            break;
        }
    }

    private DrawingRect ToPixelRect(Rect bounds)
    {
        var left = (int)Math.Floor(bounds.Left * _deviceScale);
        var top = (int)Math.Floor(bounds.Top * _deviceScale);
        var right = (int)Math.Ceiling(bounds.Right * _deviceScale);
        var bottom = (int)Math.Ceiling(bounds.Bottom * _deviceScale);
        return DrawingRect.FromLTRB(left, top, right, bottom);
    }

    private bool DockContainsScreenPoint(int x, int y)
    {
        if (y >= _dockTop + _dockHeight) return false;

        x -= _appliedPlacement.X;
        y -= _appliedPlacement.Y;
        if (DockSilhouette.ContainsGlass(DockGlassRect, DockGlassRadius, x, y)) return true;

        var layerX = x + ArtworkSideReserve;
        var layerY = y + ArtworkTopReserve;
        if (_artworkShown && layerX >= 0 && layerX < _artworkWidth && layerY >= 0 && layerY < _artworkHeight &&
            _dockArtworkCanvas[(layerY * _artworkWidth + layerX) * 4 + 3] != 0)
            return true;

        return _cursorInside && _raisedDockTiles.Count > 0 &&
            DockSilhouette.HoldsHover(new DrawingRect(0, 0, _dockWidth, _dockHeight),
                ArtworkSideReserve, ArtworkTopReserve, x, y);
    }

    private bool PassDockArtworkInputThrough(int screenX, int screenY)
    {
        var x = screenX - _appliedPlacement.X;
        var y = screenY - _appliedPlacement.Y;
        return _artworkInputViewport.Contains(x, y) &&
            DockSilhouette.ContainsGlass(DockGlassRect, DockGlassRadius, x, y);
    }

    private sealed record DockArtwork(int Width, int Height, byte[] Pixels);
    private sealed record CapturedDockArtwork(object? Source, DockArtwork Image);
}
