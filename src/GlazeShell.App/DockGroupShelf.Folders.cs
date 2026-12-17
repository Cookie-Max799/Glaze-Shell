using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace GlazeShell.App;

internal sealed partial class DockGroupShelf
{
    private const int MaxFolderEntries = 100;
    private const int FolderScanLimit = 350;
    private CancellationTokenSource? _folderLoad;
    private DockFolderLocation? _folderLocation;
    private long _lastFolderDrag;

    private bool DragInProgress => _lastFolderDrag != 0 &&
        (Environment.TickCount64 - _lastFolderDrag < 350 || OverlayWindow.IsLeftButtonDown());

    private async Task ShowFolderAsync(DockFolderLocation location)
    {
        var path = location.Path;
        if (_closed || !DockAppGroup.IsFolderPath(path)) return;
        CancelFolderLoad();
        _iconLoad?.Cancel();
        var cancellation = new CancellationTokenSource();
        _folderLoad = cancellation;
        _folderLocation = location;
        _body.Children.Clear();

        var header = new Grid { ColumnSpacing = 5 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (location.CanGoBack)
        {
            var back = MakeRow(SettingsWindow.FolderLabel(path), "\uE72B");
            var destination = location.Parent is { } parent ? SettingsWindow.FolderLabel(parent.Path) : "Содержимое плашки";
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(back, "Назад · " + destination);
            ToolTipService.SetToolTip(back, "Назад · " + destination);
            back.Click += (_, _) =>
            {
                if (!ReferenceEquals(_folderLocation, location)) return;
                if (location.Parent is { } previous)
                    _ = ShowFolderAsync(previous);
                else if (location.ReturnsToGroup && _active is { } group)
                {
                    CancelFolderLoad();
                    ShowItems(group);
                }
            };
            header.Children.Add(back);
        }
        else
        {
            header.Children.Add(new TextBlock { Text = SettingsWindow.FolderLabel(path),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
        }
        var open = new Button { Content = new FontIcon { Glyph = "\uE8A7", FontSize = 13 } };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(open, "Открыть в Проводнике");
        ToolTipService.SetToolTip(open, "Открыть в Проводнике");
        open.Click += async (_, _) =>
        {
            try
            {
                var folder = await StorageFolder.GetFolderFromPathAsync(path);
                _ = await global::Windows.System.Launcher.LaunchFolderAsync(folder);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { if (!_closed && ReferenceEquals(_folderLocation, location)) AddStatus("Не удалось открыть папку."); }
        };
        Grid.SetColumn(open, 1);
        header.Children.Add(open);
        _body.Children.Add(header);
        var entriesHost = new StackPanel { Spacing = 2 };
        _body.Children.Add(entriesHost);
        entriesHost.Children.Add(new TextBlock { Text = "Читаю папку…", Margin = new Thickness(5) });
        try
        {
            var scan = await Task.Run(() => ReadFolder(path, cancellation.Token), cancellation.Token);
            if (cancellation.IsCancellationRequested || _closed || !ReferenceEquals(_folderLoad, cancellation)) return;
            entriesHost.Children.Clear();
            if (scan.Entries.Length > 0)
                entriesHost.Children.Add(MakeFileList(scan.Entries, location));
            if (scan.Entries.Length == 0)
                entriesHost.Children.Add(new TextBlock { Text = "Папка пуста", Margin = new Thickness(5) });
            else if (scan.Truncated)
                entriesHost.Children.Add(new TextBlock { Text = "Остальное можно посмотреть в Проводнике.", Margin = new Thickness(5), TextWrapping = TextWrapping.Wrap });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!cancellation.IsCancellationRequested && !_closed)
            {
                entriesHost.Children.Clear();
                entriesHost.Children.Add(new TextBlock { Text = "Папка недоступна.", Margin = new Thickness(5) });
            }
        }
        finally
        {
            if (ReferenceEquals(_folderLoad, cancellation)) _folderLoad = null;
            cancellation.Dispose();
        }
    }

    private ListView MakeFileList(FolderEntry[] entries, DockFolderLocation location)
    {
        var list = new ListView
        {
            ItemsSource = entries,
            DisplayMemberPath = nameof(FolderEntry.Label),
            Height = Math.Min(entries.Length * 36, Math.Max(55, _height / _scale - LipHeight - 62)),
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, "Файлы в папке. Можно перетащить.");
        list.ItemClick += (_, args) =>
        {
            if (ReferenceEquals(_folderLocation, location) && args.ClickedItem is FolderEntry { IsFolder: true } folder)
                _ = ShowFolderAsync(location.OpenChild(folder.FullPath));
        };
        var initialized = new HashSet<SelectorItem>();
        list.ContainerContentChanging += (_, args) =>
        {
            var item = args.ItemContainer;
            if (args.InRecycleQueue) { item.Tag = null; return; }
            item.Tag = args.Item;
            if (!initialized.Add(item)) return;
            item.CanDrag = true;
            item.DragStarting += (_, drag) =>
            {
                if (item.Tag is FolderEntry entry) PrepareFolderDrag(entry, drag);
                else drag.Cancel = true;
            };
            item.DropCompleted += (_, _) => _lastFolderDrag = 0;
        };
        return list;
    }

    private void CancelFolderLoad()
    {
        _folderLoad?.Cancel();
        _folderLoad = null;
        _folderLocation = null;
    }

    private static FolderSnapshot ReadFolder(string path, CancellationToken cancellationToken)
    {
        var found = new List<FolderEntry>();
        var source = new DirectoryInfo(path);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System,
        };
        foreach (var entry in source.EnumerateFileSystemInfos("*", options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            found.Add(new FolderEntry(entry.Name, entry.FullName, entry is DirectoryInfo, entry.LastWriteTimeUtc));
            if (found.Count >= FolderScanLimit) break;
        }

        return new FolderSnapshot(found.OrderByDescending(entry => entry.Modified)
            .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxFolderEntries).ToArray(),
            found.Count > MaxFolderEntries);
    }

    private async void PrepareFolderDrag(FolderEntry entry, DragStartingEventArgs args)
    {
        var deferral = args.GetDeferral();
        _lastFolderDrag = Environment.TickCount64;
        try
        {
            IStorageItem item = entry.IsFolder ? await StorageFolder.GetFolderFromPathAsync(entry.FullPath) :
                await StorageFile.GetFileFromPathAsync(entry.FullPath);
            if (_closed)
            {
                args.Cancel = true;
                _lastFolderDrag = 0;
                return;
            }

            args.AllowedOperations = DataPackageOperation.Copy;
            args.Data.RequestedOperation = DataPackageOperation.Copy;
            args.Data.SetStorageItems([item], readOnly: true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            args.Cancel = true;
            _lastFolderDrag = 0;
        }
        finally { deferral.Complete(); }
    }

    private sealed record FolderEntry(string Name, string FullPath, bool IsFolder, DateTime Modified)
    {
        public string Label => IsFolder ? "📁  " + Name : Name;
    }
    private sealed record FolderSnapshot(FolderEntry[] Entries, bool Truncated);
}
