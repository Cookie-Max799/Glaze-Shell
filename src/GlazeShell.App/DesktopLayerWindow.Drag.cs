using GlazeShell.Infrastructure.Logging;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;

namespace GlazeShell.App;

internal static class DesktopFileDrag
{
    internal const string GroupApplicationFormat = "GlazeShell.DockGroup.ApplicationSelection";
    internal static IReadOnlyList<string> GroupApplicationIds { get; set; } = [];
    internal static bool IsActive { get; private set; }
    internal static WriteableBitmap? Icon { get; set; }
    internal static event Action<bool>? ActiveChanged;

    internal static void SetActive(bool active)
    {
        IsActive = active;
        ActiveChanged?.Invoke(active);
    }
}

public sealed partial class DesktopLayerWindow
{
    private bool _nativeFileDrag;
    private bool _fileDragAttempted;
    private SoftwareBitmap? _fileDragArtwork;

    private void InitializeFileDrag()
    {
        Root.AllowDrop = true;
        Root.DragStarting += OnFileDragStarting;
        Root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnFileDragOver), true);
        Root.AddHandler(UIElement.DropEvent, new DragEventHandler(OnFileDrop), true);
        Root.DragLeave += (_, _) => { if (_nativeFileDrag) DragGuide.Visibility = Visibility.Collapsed; };
    }

    private bool TryStartFileDrag(PointerPoint pointer, bool overShelf)
    {
        if (_nativeFileDrag || _fileDragAttempted || DesktopFileDrag.IsActive || (_pressedIcon?.IsDesktopFile != true && !overShelf) ||
            (_gridMouseGesture && !OverlayWindow.IsLeftButtonDown())) return false;

        _fileDragAttempted = true;
        _nativeFileDrag = true;
        _ = StartFileDragAsync(pointer);
        return true;
    }

    private async Task StartFileDragAsync(PointerPoint pointer)
    {
        var result = DataPackageOperation.None;
        try
        {
            DesktopFileDrag.Icon = _dragSelection.Length == 1 ? _pressedIcon?.Icon as WriteableBitmap : null;
            DesktopFileDrag.GroupApplicationIds = _dragSelection.Where(icon => !icon.IsDesktopFile)
                .Select(icon => icon.Path).OfType<string>().ToArray();
            DesktopFileDrag.SetActive(true);
            DragGuide.Visibility = Visibility.Collapsed;
            _lastClickedKey = null;
            result = await Root.StartDragAsync(pointer);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "DesktopLayer", "Could not start the Windows file drag.");
        }
        finally
        {
            _fileDragArtwork?.Dispose();
            _fileDragArtwork = null;
            _nativeFileDrag = false;
            DesktopFileDrag.Icon = null;
            DesktopFileDrag.GroupApplicationIds = [];
            try
            {
                DesktopFileDrag.SetActive(false);
            }
            finally
            {
                if (!_closed)
                {
                    // A rejected handoff must not kill the local gesture while the mouse is held.
                    if (result == DataPackageOperation.None && _gridMouseGesture && OverlayWindow.IsLeftButtonDown())
                    {
                        _gridPointerCaptured = false;
                        // Do not commit the stale target if Windows canceled the transfer.
                        _dropPositions = null;
                    }
                    else
                    {
                        ResetGridInteraction();
                        Root.ReleasePointerCaptures();
                        PlaceAtDesktopLevel();
                    }
                }
            }
        }
    }

    private async void OnFileDragStarting(UIElement sender, DragStartingEventArgs e)
    {
        if (!_nativeFileDrag)
        {
            e.Cancel = true;
            return;
        }

        // Drag UI must be set while the native DragStarting event is still on the
        // stack; artwork failure must never cancel an otherwise valid file transfer.
        SetFileDragArtwork(e);
        var deferral = e.GetDeferral();
        try
        {
            var paths = _dragSelection.Where(icon => icon.IsDesktopFile).Select(icon => icon.Id).ToArray();
            var items = await ReadStorageItemsAsync(paths);
            if ((items.Length == 0 && DesktopFileDrag.GroupApplicationIds.Count == 0) || _closed)
            {
                e.Cancel = true;
                return;
            }

            // Receiving apps can read/copy the files. A drop into an app must
            // never implicitly delete them from the desktop folder.
            e.AllowedOperations = DataPackageOperation.Copy;
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            if (items.Length != 0) e.Data.SetStorageItems(items, readOnly: true);
            if (DesktopFileDrag.GroupApplicationIds.Count != 0)
                e.Data.SetData(DesktopFileDrag.GroupApplicationFormat, "1");

        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            e.Cancel = true;
            _logger.Write(GlazeLogLevel.Warning, "DesktopLayer", "Could not prepare files for the Windows drag.");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void SetFileDragArtwork(DragStartingEventArgs e)
    {
        if (_dragSelection.Count(icon => icon.IsDesktopFile) == 1 &&
            _pressedIcon?.Icon is WriteableBitmap { PixelWidth: > 0 and <= 128, PixelHeight: > 0 and <= 128 } icon &&
            TrySetFileDragArtwork(e, () => SoftwareBitmap.CreateCopyFromBuffer(icon.PixelBuffer,
                BitmapPixelFormat.Bgra8, icon.PixelWidth, icon.PixelHeight, BitmapAlphaMode.Premultiplied)))
        {
            return;
        }

        // Works with vector, unavailable and multi-file icons, and never needs to
        // render the entire desktop Root to a bitmap.
        _ = TrySetFileDragArtwork(e, DesktopDragArtwork.CreateFallback);
    }

    private bool TrySetFileDragArtwork(DragStartingEventArgs e, Func<SoftwareBitmap> create)
    {
        SoftwareBitmap? artwork = null;
        try
        {
            artwork = create();
            e.DragUI.SetContentFromSoftwareBitmap(artwork);
            _fileDragArtwork?.Dispose();
            _fileDragArtwork = artwork;
            artwork = null; // Keep it alive until the drag operation completes.
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine($"GlazeShell.DesktopLayer: could not set file drag artwork. {exception}");
            return false;
        }
        finally
        {
            artwork?.Dispose();
        }
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (!_nativeFileDrag || IconsHost.ItemsPanelRoot is not DesktopTilePanel panel) return;
        _ = UpdateGridDrag(panel, e.GetPosition(panel));
        e.AcceptedOperation = _dropPositions is null ? DataPackageOperation.None : DataPackageOperation.Copy;
        e.Handled = true;
    }

    private void OnFileDrop(object sender, DragEventArgs e)
    {
        if (!_nativeFileDrag || IconsHost.ItemsPanelRoot is not DesktopTilePanel panel || panel.Geometry is not { } geometry)
            return;

        _ = UpdateGridDrag(panel, e.GetPosition(panel));
        if (_dropPositions is not null)
        {
            CommitGridPositions(geometry);
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
        e.Handled = true;
    }
}
