using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.VisualBasic.FileIO;
using global::Windows.ApplicationModel.DataTransfer;
using global::Windows.Storage;
using global::Windows.System;

namespace GlazeShell.App;

public sealed partial class DesktopLayerWindow
{
    private ContentDialog? _desktopDialog;
    private bool _fileCommandRunning;

    private enum DesktopCreation { Folder, File, Shortcut, Archive }

    private static string DesktopFolder => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    private async Task RunDesktopCommandAsync(Func<Task> action)
    {
        if (_fileCommandRunning) return;
        _fileCommandRunning = true;
        try
        {
            await Task.Yield();
            if (!_closed) await action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            COMException or ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception or TimeoutException)
        {
            if (!_closed)
            {
                await ShowDesktopDialogAsync(new ContentDialog
                {
                    Title = "Не удалось выполнить действие",
                    Content = new TextBlock { Text = exception.Message, TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap },
                    CloseButtonText = "Закрыть",
                });
            }
        }
        finally
        {
            _fileCommandRunning = false;
        }
    }

    private async Task<ContentDialogResult> ShowDesktopDialogAsync(ContentDialog dialog)
    {
        if (_closed || Root.XamlRoot is null) return ContentDialogResult.None;
        _contextFlyout?.Hide();
        OverlayWindow.SetNonActivating(_hwnd, false);
        _ = OverlayWindow.ActivateForInput(_hwnd);
        dialog.XamlRoot = Root.XamlRoot;
        _desktopDialog = dialog;
        try
        {
            ThemeApplicator.PrepareGlazeDialog(dialog, Root);
            return await dialog.ShowAsync();
        }
        finally
        {
            _desktopDialog = null;
            if (!_closed)
            {
                PlaceAtDesktopLevel();
                _ = IconsHost.Focus(FocusState.Programmatic);
            }
        }
    }

    private async Task<string?> PromptAsync(string title, string label, string value, Func<string, bool> validate)
    {
        var input = new TextBox { Header = label, Text = value, MinWidth = 280 };
        var dialog = new ContentDialog
        {
            Title = title,
            Content = input,
            PrimaryButtonText = "Готово",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = validate(value),
        };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = validate(input.Text.Trim());
        dialog.Opened += (_, _) =>
        {
            input.Focus(Microsoft.UI.Xaml.FocusState.Programmatic);
            input.SelectAll();
        };
        return await ShowDesktopDialogAsync(dialog) == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private static bool IsFileName(string name) =>
        name.Length > 0 && name is not "." and not ".." && !name.EndsWith('.') &&
        name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static bool HasFileClipboard()
    {
        try { return Clipboard.GetContent().Contains(StandardDataFormats.StorageItems); }
        catch (COMException) { return false; }
    }

    private static async Task CopyAsync(string[] paths, bool cut)
    {
        if (paths.Length == 0) return;
        var items = await ReadStorageItemsAsync(paths);
        var package = new DataPackage { RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy };
        package.SetStorageItems(items);
        Clipboard.SetContent(package);
    }

    private static async Task<IStorageItem[]> ReadStorageItemsAsync(string[] paths)
    {
        var items = new List<IStorageItem>(paths.Length);
        foreach (var path in paths)
        {
            IStorageItem item = Directory.Exists(path)
                ? await StorageFolder.GetFolderFromPathAsync(path)
                : await StorageFile.GetFileFromPathAsync(path);
            items.Add(item);
        }
        return items.ToArray();
    }

    private async Task PasteAsync(string? folder = null, bool shortcuts = false)
    {
        var clipboard = Clipboard.GetContent();
        if (!clipboard.Contains(StandardDataFormats.StorageItems)) return;
        var paths = (await clipboard.GetStorageItemsAsync()).Select(item => item.Path)
            .Where(path => !string.IsNullOrEmpty(path)).ToArray();
        var move = !shortcuts && clipboard.RequestedOperation == DataPackageOperation.Move;
        var destination = folder ?? DesktopFolder;
        await Task.Run(() =>
        {
            foreach (var path in paths)
            {
                if (move && string.Equals(Path.GetDirectoryName(path), destination, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (shortcuts)
                {
                    WriteShortcut(UniquePath(destination, Path.GetFileNameWithoutExtension(path) + ".lnk"), path);
                    continue;
                }
                var target = UniquePath(destination, Path.GetFileName(path), Directory.Exists(path));
                Transfer(path, target, move);
            }
        });
        if (move) clipboard.ReportOperationCompleted(DataPackageOperation.Move);
        await ViewModel.RefreshFilesAsync();
    }

    private async Task RenameAsync(string path)
    {
        var name = await PromptAsync("Переименовать", "Имя", Path.GetFileName(path), IsFileName);
        if (name is null) return;
        var target = Path.Combine(Path.GetDirectoryName(path)!, name);
        if (target == path) return;
        await Task.Run(() =>
        {
            if (Directory.Exists(path)) Directory.Move(path, target);
            else File.Move(path, target);
        });
        var oldKey = "file:" + path;
        var newKey = "file:" + target;
        ChangeGrid(_grid with
        {
            Placements = _grid.Placements.Select(p =>
                StringComparer.OrdinalIgnoreCase.Equals(p.Key, oldKey) ? p with { Key = newKey } : p).ToArray(),
        }, remember: false);
        await ViewModel.RefreshFilesAsync();
    }

    private async Task RenameIconAsync(DesktopIconViewModel icon)
    {
        if (icon.IsDesktopFile && icon.Path is { } path)
        {
            await RenameAsync(path);
            return;
        }
        var label = await PromptAsync("Переименовать ярлык Glaze", "Имя", icon.Name, value => !string.IsNullOrWhiteSpace(value));
        if (label is not null && label != icon.Name && !ViewModel.Rename(icon, label))
            throw new IOException("Ярлык Glaze больше не находится на рабочем столе.");
    }

    private async Task DuplicateAsync(string[] paths)
    {
        await Task.Run(() =>
        {
            foreach (var path in paths)
            {
                var directory = Directory.Exists(path);
                var target = UniquePath(Path.GetDirectoryName(path)!, Path.GetFileName(path), directory);
                Transfer(path, target, move: false);
            }
        });
        await ViewModel.RefreshFilesAsync();
    }

    private async Task CreateAsync(DesktopCreation creation)
    {
        var shortcutTarget = creation == DesktopCreation.Shortcut
            ? await PromptAsync("Создать ярлык", "Путь к файлу или папке", "",
                value => Path.IsPathFullyQualified(value))
            : null;
        if (creation == DesktopCreation.Shortcut &&
            (shortcutTarget is null || !File.Exists(shortcutTarget) && !Directory.Exists(shortcutTarget)))
        {
            if (shortcutTarget is not null) throw new FileNotFoundException("Указанный файл или папка не найдены.");
            return;
        }
        var defaultName = creation switch
        {
            DesktopCreation.Folder => "Новая папка",
            DesktopCreation.File => "Новый файл.txt",
            DesktopCreation.Archive => "Новый архив.zip",
            _ => Path.GetFileNameWithoutExtension(shortcutTarget) ?? "Новый ярлык",
        };
        var name = await PromptAsync("Создать на рабочем столе", "Имя", defaultName, IsFileName);
        if (name is null) return;
        await Task.Run(() =>
        {
            if (creation == DesktopCreation.Shortcut && !name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                name += ".lnk";
            if (creation == DesktopCreation.Archive && !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                name += ".zip";
            var path = UniquePath(DesktopFolder, name, creation == DesktopCreation.Folder);
            switch (creation)
            {
                case DesktopCreation.Folder: Directory.CreateDirectory(path); break;
                case DesktopCreation.File: using (File.Open(path, FileMode.CreateNew)) { } break;
                case DesktopCreation.Shortcut: WriteShortcut(path, shortcutTarget!); break;
                case DesktopCreation.Archive: WriteArchive(path, []); break;
            }
        });
        await ViewModel.RefreshFilesAsync();
    }

    private async Task CreateFileShortcutsAsync(string[] paths)
    {
        await Task.Run(() =>
        {
            foreach (var path in paths)
            {
                WriteShortcut(UniquePath(DesktopFolder, Path.GetFileNameWithoutExtension(path) + ".lnk"), path);
            }
        });
        await ViewModel.RefreshFilesAsync();
    }

    private async Task DeleteAsync(DesktopIconViewModel[] selection)
    {
        if (selection.Length == 0) return;
        var paths = GetFilePaths(selection);
        var message = paths.Length == selection.Length ? "Элементы можно будет восстановить из корзины."
            : paths.Length == 0 ? "Выбранные ярлыки будут убраны с рабочего стола."
            : "Файлы и папки будут перемещены в корзину. Ярлыки приложений будут убраны из сетки.";
        if (await ShowDesktopDialogAsync(new ContentDialog
        {
            Title = paths.Length > 0 ? "Переместить в корзину?" : "Убрать с рабочего стола?",
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = paths.Length > 0 ? "В корзину" : "Убрать",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Close,
        }) != ContentDialogResult.Primary) return;

        if (paths.Length > 0 && !await Task.Run(() => ShellRecycleBin.TryMove(_hwnd, paths)))
        {
            await ViewModel.RefreshFilesAsync();
            return; // Windows canceled the move; do not remove the Glaze shortcuts either.
        }
        foreach (var icon in selection.Where(icon => !icon.IsDesktopFile)) ViewModel.Remove(icon);
        await ViewModel.RefreshFilesAsync();
    }

    private static async Task OpenWithAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        if (!await Launcher.LaunchFileAsync(file, new LauncherOptions { DisplayApplicationPicker = true }))
            throw new IOException("Windows не удалось открыть выбранный файл.");
    }

    private static Task OpenTerminalAsync()
    {
        var directory = DesktopFolder;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("Папка рабочего стола недоступна.");
        try
        {
            using var terminal = Process.Start(new ProcessStartInfo("wt.exe")
            {
                UseShellExecute = true,
                WorkingDirectory = directory,
                ArgumentList = { "-d", directory },
            });
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode is 2 or 3)
        {
            using var powershell = Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = true,
                WorkingDirectory = directory,
            });
        }
        return Task.CompletedTask;
    }

    private static async Task OpenItemLocationAsync(string path, bool shortcut)
    {
        if (shortcut)
        {
            var target = await Task.Run(() =>
                ShellLinkResolver.TryResolve(path, out var link, out _) ? link?.Path : null);
            if (target is not null && Path.IsPathFullyQualified(target) && (File.Exists(target) || Directory.Exists(target)))
            {
                ShellTargets.ShowInExplorer(target);
                return;
            }
        }
        ShellTargets.ShowInExplorer(path);
    }

    private Task ShowWindowsNewMenuAsync() => ShowClassicMenuAsync(DesktopFolder, folderBackground: true);

    private async Task LoadNewFileTemplatesAsync()
    {
        try
        {
            var registered = await Task.Run(ShellNewFile.ReadRegistered);
            _newFileTemplates = registered.Where(template =>
                !new[] { ".txt", ".lnk", ".zip" }.Contains(template.Extension, StringComparer.OrdinalIgnoreCase)).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        {
            Trace.WriteLine($"GlazeShell.DesktopLayer: reading file templates failed. {exception}");
        }
    }

    private async Task CreateFromTemplateAsync(ShellNewFile template)
    {
        var name = await PromptAsync("Создать на рабочем столе", "Имя", "Новый документ" + template.Extension, IsFileName);
        if (name is null) return;
        if (!name.EndsWith(template.Extension, StringComparison.OrdinalIgnoreCase)) name += template.Extension;
        var target = UniquePath(DesktopFolder, name);
        await Task.Run(() => template.Create(target));
        await ViewModel.RefreshFilesAsync();
    }

    private Task ShowClassicMenuAsync(string parsingName, bool folderBackground = false)
    {
        _contextFlyout?.Hide();
        _ = OverlayWindow.ActivateForInput(_hwnd);
        try
        {
            if (!ShellContextMenu.Show(_hwnd, parsingName, folderBackground))
                throw new IOException("Windows не удалось открыть контекстное меню для этого элемента.");
        }
        finally
        {
            PlaceAtDesktopLevel();
        }
        return Task.CompletedTask;
    }

    private Task PinWindowsAsync(string parsingName, params string[] verbs)
    {
        _contextFlyout?.Hide();
        return ShellContextMenu.TryInvoke(_hwnd, parsingName, verbs) ? Task.CompletedTask : ShowClassicMenuAsync(parsingName);
    }

    private async Task PinTaskbarAsync(DesktopIconViewModel icon, string? parsingName)
    {
        _contextFlyout?.Hide();
        if (DockAvailable && PinToDock is { } pin && await ViewModel.FindApplicationIdAsync(icon) is { } applicationId)
        {
            if (_closed) return;
            if (!pin(applicationId, out var added))
                throw new IOException("В Dock больше нет места для закреплённых приложений.");
            if (added) await AnimatePinAsync(icon, applicationId);
            return;
        }
        if (parsingName is not null) await PinWindowsAsync(parsingName, "taskbarpin");
    }

    private async Task ShareAsync(string[] paths)
    {
        var items = await ReadStorageItemsAsync(paths);
        if (_closed) return;
        _ = OverlayWindow.ActivateForInput(_hwnd);
        var manager = DataTransferManagerInterop.GetForWindow(_hwnd);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.DataRequested += OnDataRequested;
        try
        {
            DataTransferManagerInterop.ShowShareUIForWindow(_hwnd);
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            manager.DataRequested -= OnDataRequested;
            PlaceAtDesktopLevel();
        }

        void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs eventArgs)
        {
            try
            {
                eventArgs.Request.Data.Properties.Title = items.Length == 1 ? items[0].Name : "Файлы рабочего стола";
                eventArgs.Request.Data.SetStorageItems(items);
                requested.TrySetResult();
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException)
            {
                requested.TrySetException(exception);
            }
        }
    }

    private async Task CompressAsync(string[] paths)
    {
        var stem = paths.Length == 1 ? Path.GetFileNameWithoutExtension(paths[0]) : "Архив";
        await Task.Run(() => WriteArchive(UniquePath(DesktopFolder, stem + ".zip"), paths));
        await ViewModel.RefreshFilesAsync();
    }

    private static void WriteArchive(string target, string[] paths)
    {
        var folders = paths.Where(Directory.Exists).ToDictionary(path => path, path => ReadFolderForCopy(path, path).ToArray());
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stream = File.Open(target, FileMode.CreateNew);
        try
        {
            using (stream)
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var path in paths)
                {
                    var name = Path.GetFileName(path);
                    for (var suffix = 2; !names.Add(name); suffix++)
                        name = $"{Path.GetFileNameWithoutExtension(path)} ({suffix}){Path.GetExtension(path)}";
                    if (!folders.TryGetValue(path, out var entries))
                    {
                        archive.CreateEntryFromFile(path, name);
                        continue;
                    }
                    archive.CreateEntry(name + "/");
                    foreach (var entry in entries)
                    {
                        var archiveName = name + "/" + entry.RelativePath.Replace('\\', '/');
                        if (entry.IsDirectory) archive.CreateEntry(archiveName + "/");
                        else archive.CreateEntryFromFile(Path.Combine(path, entry.RelativePath), archiveName);
                    }
                }
            }
        }
        catch
        {
            try { File.Delete(target); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { Trace.WriteLine(exception); }
            throw;
        }
    }

    private static string UniquePath(string folder, string name, bool directory = false)
    {
        if (string.IsNullOrEmpty(folder)) throw new IOException("Папка рабочего стола недоступна.");
        var stem = directory ? name : Path.GetFileNameWithoutExtension(name);
        var extension = directory ? "" : Path.GetExtension(name);
        var target = Path.Combine(folder, name);
        for (var index = 2; File.Exists(target) || Directory.Exists(target); index++)
        {
            target = Path.Combine(folder, $"{stem} ({index}){extension}");
        }
        return target;
    }

    private static void Transfer(string source, string target, bool move)
    {
        if (!Directory.Exists(source))
        {
            if (move) File.Move(source, target);
            else File.Copy(source, target);
            return;
        }

        var sourceRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)) + Path.DirectorySeparatorChar;
        if (Path.GetFullPath(target).StartsWith(sourceRoot, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Нельзя перенести папку внутрь неё самой.");
        if (move) FileSystem.MoveDirectory(source, target, overwrite: false);
        else
        {
            var entries = ReadFolderForCopy(source, source).ToArray();
            Directory.CreateDirectory(target);
            foreach (var entry in entries)
            {
                var destination = Path.Combine(target, entry.RelativePath);
                if (entry.IsDirectory) Directory.CreateDirectory(destination);
                else File.Copy(Path.Combine(source, entry.RelativePath), destination);
            }
        }
    }

    private static IEnumerable<(string RelativePath, bool IsDirectory)> ReadFolderForCopy(string root, string source)
    {
        if (File.GetAttributes(source).HasFlag(System.IO.FileAttributes.ReparsePoint))
            throw new IOException("Копирование ссылок на папки не поддерживается.");
        foreach (var file in Directory.EnumerateFiles(source))
            yield return (Path.GetRelativePath(root, file), false);
        foreach (var folder in Directory.EnumerateDirectories(source))
        {
            yield return (Path.GetRelativePath(root, folder), true);
            foreach (var entry in ReadFolderForCopy(root, folder)) yield return entry;
        }
    }

    private static void WriteShortcut(string path, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try
            {
                shortcut.TargetPath = target;
                shortcut.Save();
            }
            finally { Marshal.FinalReleaseComObject((object)shortcut); }
        }
        finally { Marshal.FinalReleaseComObject((object)shell); }
    }
}
