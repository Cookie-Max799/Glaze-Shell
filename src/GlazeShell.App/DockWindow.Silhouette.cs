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
    private readonly ConditionalWeakTable<DockArtworkMipMap, DockArtworkMipMap> _monochromeDockArtwork = new();
    private bool _dockMonochromeIcons;
    private global::Windows.UI.Color _dockIconInk;
    private readonly ConditionalWeakTable<WriteableBitmap, DockArtworkMipMap> _dockIconPixels = new();
    private readonly ConditionalWeakTable<FrameworkElement, CapturedDockArtwork> _fallbackArtwork = new();
    private readonly HashSet<FrameworkElement> _capturingArtwork = [];
    private readonly List<Border> _artworkTargets = [];
    private readonly HashSet<FrameworkElement> _mirroredArtwork = [];
    private readonly HashSet<FrameworkElement> _frameMirrors = [];
    private bool _idleArtworkRefreshQueued;
    private readonly DockClickGesture<DockPressTarget> _dockClicks = new();
    private LayeredDockArtwork? _dockArtwork;
    private byte[] _dockArtworkCanvas = [];
    private int[] _dockArtworkOwners = [];
    private PixelRect _presentedArtworkBounds;
    private int _artworkWidth;
    private int _artworkHeight;
    private bool _artworkShown;
    private (DrawingRect Glass, int Radius)? _appliedGlass;

    private int DockGlassTop => Math.Clamp(
        (int)Math.Round(DockSilhouette.GlassInsetDips * _layoutScale * _deviceScale), 0, Math.Max(0, _dockHeight - 1));

    private DrawingRect DockGlassRect => new(0, DockGlassTop, _dockWidth, _dockHeight - DockGlassTop);

    private int ArtworkSideReserve => Math.Max(1, (int)Math.Ceiling(TileSize * _layoutScale * _deviceScale));
    private int ArtworkTopReserve => Math.Max(1, (int)Math.Ceiling(DockSilhouette.ArtworkTopReserveDips(TileSize) * _layoutScale * _deviceScale));

    private int PreviewDockTop => _appliedPlacement.Y - Math.Max(0, ArtworkTopReserve - (int)Math.Ceiling(4 * _layoutScale * _deviceScale));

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
            _dockArtworkOwners = new int[width * height];
            _artworkWidth = width;
            _artworkHeight = height;
        }
        else
        {
            Array.Clear(_dockArtworkCanvas);
            Array.Clear(_dockArtworkOwners);
        }
        _artworkTargets.Clear();
        _frameMirrors.Clear();
        var viewportBounds = ToPixelRect(DockScroll.TransformToVisual(Root).TransformBounds(
            new Rect(0, 0, DockScroll.ActualWidth, DockScroll.ActualHeight)));
        var viewport = DockScroll.ScrollableWidth > 0.5
            ? DrawingRect.FromLTRB(viewportBounds.Left + side, 0, viewportBounds.Right + side, height)
            : new DrawingRect(0, 0, width, height);

        // A ready icon always uses this same compositing path, including when
        // motion reaches exactly 1.0x. Motion no longer changes visual owners.
        for (var index = 0; index < ViewModel.Items.Count; index++)
        {
            var item = ViewModel.Items[index];
            if (item.IsSeparator ||
                TileAt(index) is not { IsLoaded: true, Child: Grid content } tile) continue;
            foreach (var child in content.Children)
            {
                if (child is FrameworkElement element)
                    RenderAvailableDockArtwork(tile, element, viewport, side, topReserve,
                        _dockMonochromeIcons && item.Kind == DockItemKind.Application);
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
            _dockArtwork.SetInputTransparent(DesktopFileDrag.IsActive);
            _dockArtwork.OwnsInputAt = (x, y) => GetArtworkOwner(x, y) != 0;
            _dockArtwork.PointerMessage += OnDockArtworkPointer;
            _dockArtwork.FileDragHoverChanged += OnArtworkFileDragHover;
            _dockArtwork.CanDropFile = (x, y) => CanRecycleAt((x, y));
            _dockArtwork.DropFiles = OnArtworkFileDrop;
            _dockArtwork.FileDropCaption = RecycleDropCaption;
        }
        _presentedArtworkBounds = new PixelRect(_appliedPlacement.X - side, _appliedPlacement.Y - topReserve, width, height);
        _artworkShown = _dockArtwork.Present(_presentedArtworkBounds, _dockArtworkCanvas);
        if (!_artworkShown)
        {
            DisposeDockArtwork();
            return;
        }

        foreach (var element in _mirroredArtwork)
        {
            if (!_frameMirrors.Contains(element)) element.Opacity = 1;
        }
        _mirroredArtwork.Clear();
        foreach (var element in _frameMirrors)
        {
            if (element.Opacity != 0) element.Opacity = 0;
            _mirroredArtwork.Add(element);
        }
    }

    private bool MoveDockArtwork(int dx, int dy)
    {
        if (_closed || _nativeHiddenForHandoff || _reveal <= .001 || !_artworkShown ||
            _dockArtwork is not { } artwork) return false;

        var moved = _presentedArtworkBounds with { X = _presentedArtworkBounds.X + dx, Y = _presentedArtworkBounds.Y + dy };
        if (!artwork.TryMove(moved)) return false;
        _presentedArtworkBounds = moved;
        return true;
    }

    private void QueueIdleArtworkRefresh()
    {
        if (_closed || _idleArtworkRefreshQueued) return;
        _idleArtworkRefreshQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _idleArtworkRefreshQueued = false;
            if (!_closed) RefreshDockRegion();
        });
    }

    private void OnArtworkElementLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        if (!_artworkTokens.ContainsKey(element))
            _artworkTokens[element] = element.RegisterPropertyChangedCallback(
                sender is Image ? Image.SourceProperty : UIElement.VisibilityProperty, OnArtworkElementChanged);
        QueueIdleArtworkRefresh();
    }

    private void OnArtworkElementUnloaded(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        if (_artworkTokens.Remove(element, out var token))
            element.UnregisterPropertyChangedCallback(sender is Image ? Image.SourceProperty : UIElement.VisibilityProperty, token);
        QueueIdleArtworkRefresh();
    }

    private readonly Dictionary<FrameworkElement, long> _artworkTokens = [];

    private void OnArtworkElementChanged(DependencyObject sender, DependencyProperty property) =>
        QueueIdleArtworkRefresh();
    private void RenderAvailableDockArtwork(Border tile, FrameworkElement element, DrawingRect viewport,
        int side, int topReserve, bool monochrome)
    {
        if (element is Image { Name: "ApplicationIcon", Visibility: Visibility.Visible,
                Source: WriteableBitmap image })
        {
            RenderDockArtwork(tile, element, _dockIconPixels.GetValue(image, ReadArtwork), viewport, side, topReserve, monochrome);
        }
        else if (NeedsArtworkCapture(element))
        {
            if (TryGetCapturedArtwork(element, out var saved))
                RenderDockArtwork(tile, element, saved, viewport, side, topReserve, monochrome);
            else
                QueueFallbackArtwork(element);
        }
    }

    private void RenderDockArtwork(Border tile, FrameworkElement element, DockArtworkMipMap artwork,
        DrawingRect viewport, int side, int topReserve, bool monochrome)
    {
        if (monochrome)
            artwork = _monochromeDockArtwork.GetValue(artwork, RecolorDockArtwork);
        var area = element.TransformToVisual(Root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        var scale = Math.Min(area.Width / artwork.Width, area.Height / artwork.Height);
        var width = artwork.Width * scale;
        var height = artwork.Height * scale;
        var bounds = new DrawingRectF((float)((area.X + (area.Width - width) / 2) * _deviceScale + side),
            (float)((area.Y + (area.Height - height) / 2) * _deviceScale + topReserve),
            (float)(width * _deviceScale), (float)(height * _deviceScale));
        var sampled = artwork.SelectFilter(bounds.Width, bounds.Height);
        if (DockArtworkBlend.Render(_dockArtworkCanvas, _artworkWidth, bounds, viewport,
            default, 0, sampled.Fine.Pixels, sampled.Fine.Width, sampled.Fine.Height, tile.Opacity, paintInsideGlass: true,
            owners: _dockArtworkOwners, owner: _artworkTargets.Count + 1,
            coarse: sampled.Coarse, coarseWeight: sampled.CoarseWeight))
        {
            _frameMirrors.Add(element);
            _artworkTargets.Add(tile);
        }
    }

    private DockArtworkMipMap RecolorDockArtwork(DockArtworkMipMap artwork)
    {
        var source = artwork.SelectLevel(artwork.Width, artwork.Height);
        return new DockArtworkMipMap(source.Width, source.Height,
            MonochromeIcon.KeepRelief(source.Pixels, _dockIconInk.R, _dockIconInk.G, _dockIconInk.B));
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
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DockArtworkMipMap? artwork)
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
            var width = Math.Max(32, (int)Math.Ceiling(element.ActualWidth * _deviceScale * DockSilhouette.TileHoverScale * 1.2));
            var height = Math.Max(32, (int)Math.Ceiling(element.ActualHeight * _deviceScale * DockSilhouette.TileHoverScale * 1.2));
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
                new DockArtworkMipMap(bitmap.PixelWidth, bitmap.PixelHeight, buffer)));
            QueueIdleArtworkRefresh();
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

    private static DockArtworkMipMap ReadArtwork(WriteableBitmap image)
    {
        var buffer = new byte[checked(image.PixelWidth * image.PixelHeight * 4)];
        using var stream = image.PixelBuffer.AsStream();
        stream.ReadExactly(buffer);
        return new DockArtworkMipMap(image.PixelWidth, image.PixelHeight, buffer);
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
        if (message == 0x020A)
        {
            _ = DispatcherQueue.TryEnqueue(() => ScrollDockBy(scrollDelta));
            return;
        }
        var button = message is 0x0204 or 0x0205 ? DockPointerButton.Context : DockPointerButton.Primary;
        if (message is 0x0201 or 0x0204)
        {
            PressDockTile(button, HitDockTileAt(screenX, screenY), screenX, screenY);
        }
        else
        {
            ReleaseDockTile(button, screenX, screenY);
        }
    }

    private void PressDockTile(DockPointerButton button, Border? tile, int screenX, int screenY)
    {
        if (FileDragActive)
        {
            _dockClicks.Cancel();
            return;
        }

        if (_previewSelectionPending) return;

        var target = tile is { DataContext: DockItemViewModel item } ? new DockPressTarget(tile, item) : null;
        _dockClicks.Press(button, target, screenX, screenY, Environment.TickCount64);
    }

    private void ReleaseDockTile(DockPointerButton button, int screenX, int screenY)
    {
        if (FileDragActive)
        {
            _dockClicks.Cancel();
            return;
        }

        var tolerance = Math.Max(5, (int)Math.Round(6 * _deviceScale));
        if (_dockClicks.Release(button, screenX, screenY, tolerance, Environment.TickCount64) is not { } target) return;
        var previewEpoch = _previewSelectionEpoch;

        _ = DispatcherQueue.TryEnqueue(async () =>
        {
            if (_closed || _nativeHiddenForHandoff || _previewSelectionPending || previewEpoch != _previewSelectionEpoch ||
                !target.Tile.IsLoaded ||
                !ReferenceEquals(target.Tile.DataContext, target.Item)) return;
            if (button == DockPointerButton.Primary) await ActivateTileAsync(target.Tile, target.Item);
            else ShowTileContext(target.Tile, target.Item, new Point(target.Tile.ActualWidth / 2, 0));
        });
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

        if (GetArtworkOwner(x, y) != 0) return true;
        x -= _appliedPlacement.X;
        y -= _appliedPlacement.Y;
        if (DockSilhouette.ContainsGlass(DockGlassRect, DockGlassRadius, x, y)) return true;

        return _cursorInside && _raisedDockTiles.Count > 0 &&
            DockSilhouette.HoldsHover(new DrawingRect(0, 0, _dockWidth, _dockHeight),
                ArtworkSideReserve, ArtworkTopReserve, x, y);
    }

    private Border? HitDockTileAt(int screenX, int screenY)
    {
        var owner = GetArtworkOwner(screenX, screenY);
        if (owner > 0 && owner <= _artworkTargets.Count) return _artworkTargets[owner - 1];

        // Clicks on a transparent pixel within the icon's tile still count.
        if (!DockSilhouette.ContainsGlass(DockGlassRect, DockGlassRadius,
            screenX - _appliedPlacement.X, screenY - _appliedPlacement.Y)) return null;
        var point = new Point((screenX - _appliedPlacement.X) / _deviceScale,
            (screenY - _appliedPlacement.Y) / _deviceScale);
        for (var index = ViewModel.Items.Count - 1; index >= 0; index--)
        {
            if (ViewModel.Items[index].IsSeparator ||
                TileAt(index) is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } tile) continue;
            if (tile.TransformToVisual(Root)
                .TransformBounds(new Rect(0, 0, tile.ActualWidth, tile.ActualHeight)).Contains(point)) return tile;
        }
        return null;
    }
    private int GetArtworkOwner(int screenX, int screenY)
    {
        if (!_artworkShown) return 0;
        var x = screenX - _presentedArtworkBounds.X;
        var y = screenY - _presentedArtworkBounds.Y;
        return x >= 0 && x < _artworkWidth && y >= 0 && y < _artworkHeight
            ? _dockArtworkOwners[y * _artworkWidth + x]
            : 0;
    }

    private sealed record DockPressTarget(Border Tile, DockItemViewModel Item);

    private sealed record CapturedDockArtwork(object? Source, DockArtworkMipMap Image);
}
