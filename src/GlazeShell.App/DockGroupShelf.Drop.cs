using GlazeShell.Core.Models;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace GlazeShell.App;

internal sealed partial class DockGroupShelf
{
    internal Func<Guid, IReadOnlyList<string>, IReadOnlyList<string>, bool>? SaveDrop { get; set; }

    private void InitializeGroupDrop()
    {
        _root.AllowDrop = true;
        _root.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnGroupDragOver), true);
        _root.AddHandler(UIElement.DropEvent, new DragEventHandler(OnGroupDrop), true);
    }

    private static bool IsDesktopGroupDrag(DataPackageView data) =>
        DesktopFileDrag.IsActive && data.Contains(DesktopFileDrag.GroupApplicationFormat);

    private void OnGroupDragOver(object sender, DragEventArgs e)
    {
        if (_closed || _paging || _active is null ||
            (!IsDesktopGroupDrag(e.DataView) && !e.DataView.Contains(StandardDataFormats.StorageItems))) return;

        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Добавить в плашку";
        _holdUntil = Environment.TickCount64 + 210;
        SetReveal(title: true, open: true);
    }

    private async void OnGroupDrop(object sender, DragEventArgs e)
    {
        if (_closed || _paging || _active is not { } group || SaveDrop is not { } save) return;
        var localDrag = IsDesktopGroupDrag(e.DataView);
        var hasFiles = e.DataView.Contains(StandardDataFormats.StorageItems);
        if (!localDrag && !hasFiles) return;

        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        var deferral = e.GetDeferral();
        try
        {
            // Copy membership only. Nothing here moves, deletes, or executes the dropped files.
            var appIds = localDrag ? DesktopFileDrag.GroupApplicationIds.Take(DockAppGroup.MaxApps).ToList() : [];
            var folders = new List<string>();
            if (hasFiles)
            {
                var items = await e.DataView.GetStorageItemsAsync();
                foreach (var item in items.Take(DockAppGroup.MaxApps + DockAppGroup.MaxFolders))
                {
                    if (item is StorageFolder && DockAppGroup.IsFolderPath(item.Path))
                        folders.Add(item.Path);
                    else if (item is StorageFile && DockAppGroup.LocalEntryId(item.Path) is { } shortcut)
                        appIds.Add(shortcut);
                }
            }

            if (_closed || _active?.Id != group.Id) return;
            _holdUntil = Environment.TickCount64 + 850;
            SetReveal(title: true, open: true);
            if (save(group.Id, appIds, folders)) e.AcceptedOperation = DataPackageOperation.Copy;
            else AddStatus(appIds.Count == 0 && folders.Count == 0
                ? "Сюда можно добавить приложения, файлы и локальные папки."
                : "Элементы уже в плашке или в ней нет свободных мест.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!_closed) AddStatus("Не удалось добавить элементы.");
        }
        finally { deferral.Complete(); }
    }
}
