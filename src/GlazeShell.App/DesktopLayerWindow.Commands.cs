using GlazeShell.App.Presentation;
using GlazeShell.Core.Display;
using GlazeShell.Windows.Shell;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using global::Windows.System;

namespace GlazeShell.App;

public sealed partial class DesktopLayerWindow
{
    private int _sortVersion;
    private bool _applyingSort;
    private DesktopIconViewModel[]? _orderBeforeSort;
    private IReadOnlyList<ShellNewFile> _newFileTemplates = [];

    private void AddGridCommands(MenuFlyout menu)
    {
        var view = AddSubmenu(menu.Items, "Просмотр", "");
        AddToggle(view.Items, "Крупные значки", _grid.IconSize == 68, () => ChangeGrid(_grid with { IconSize = 68 }));
        AddToggle(view.Items, "Обычные значки", _grid.IconSize == 48, () => ChangeGrid(_grid with { IconSize = 48 }));
        AddToggle(view.Items, "Мелкие значки", _grid.IconSize == 36, () => ChangeGrid(_grid with { IconSize = 36 }));
        var spacing = AddSubmenu(view.Items, "Расстояние между значками");
        AddToggle(spacing.Items, "Маленькое", _grid.Spacing == 4, () => ChangeGrid(_grid with { Spacing = 4 }));
        AddToggle(spacing.Items, "Обычное", _grid.Spacing == 8, () => ChangeGrid(_grid with { Spacing = 8 }));
        AddToggle(spacing.Items, "Большое", _grid.Spacing == 16, () => ChangeGrid(_grid with { Spacing = 16 }));
        view.Items.Add(new MenuFlyoutSeparator());
        AddToggle(view.Items, "Автоматически упорядочивать", _grid.AutoArrange,
            () => ChangeGrid(_grid with { AutoArrange = !_grid.AutoArrange }));
        AddToggle(view.Items, "Выравнивать по сетке", _grid.Snap,
            () => ChangeGrid(_grid with { Snap = !_grid.Snap }));
        AddToggle(view.Items, "Показывать значки рабочего стола", _grid.ShowIcons,
            () => ChangeGrid(_grid with { ShowIcons = !_grid.ShowIcons }));

        var sort = AddSubmenu(menu.Items, "Сортировка", "");
        AddSortOption(sort, "По имени", DesktopGridSort.Name);
        AddSortOption(sort, "По размеру", DesktopGridSort.Size);
        AddSortOption(sort, "По типу", DesktopGridSort.Type);
        AddSortOption(sort, "По дате изменения", DesktopGridSort.Modified);
        AddCommand(menu.Items, "Обновить", "", RefreshDesktopAsync);
        menu.Items.Add(new MenuFlyoutSeparator());

        var canPaste = HasFileClipboard();
        AddCommand(menu.Items, "Вставить", "", () => PasteAsync(), canPaste, "Ctrl+V");
        AddCommand(menu.Items, "Вставить ярлык", "", () => PasteAsync(shortcuts: true), canPaste);
        AddCommand(menu.Items, "Отменить изменение сетки", "", () =>
        {
            UndoGrid();
            return Task.CompletedTask;
        }, _undoGrid is not null, "Ctrl+Z");

        var create = AddSubmenu(menu.Items, "Создать", "");
        AddCommand(create.Items, "Папку", "", () => CreateAsync(DesktopCreation.Folder));
        AddCommand(create.Items, "Ярлык", "", () => CreateAsync(DesktopCreation.Shortcut));
        AddCommand(create.Items, "Текстовый документ", "", () => CreateAsync(DesktopCreation.File));
        AddCommand(create.Items, "ZIP-архив", "", () => CreateAsync(DesktopCreation.Archive));
        foreach (var template in _newFileTemplates)
            AddCommand(create.Items, template.DisplayName, "", () => CreateFromTemplateAsync(template));
        AddCommand(create.Items, "Другие типы файлов Windows…", "", ShowWindowsNewMenuAsync);
        menu.Items.Add(new MenuFlyoutSeparator());
    }

    private CommandBarFlyout CreateItemMenu(DesktopIconViewModel icon)
    {
        var menu = new CommandBarFlyout { AlwaysExpanded = true };
        var selection = GetSelection();
        var paths = GetFilePaths(selection);
        var allFiles = paths.Length > 0 && paths.Length == selection.Length;
        var path = icon.IsDesktopFile ? icon.Path : icon.ExecutablePath;
        var shellItem = path ?? (!string.IsNullOrEmpty(icon.ApplicationUserModelId)
            ? @"shell:AppsFolder\" + icon.ApplicationUserModelId : null);
        var extension = Path.GetExtension(path);
        var executable = extension?.Equals(".exe", StringComparison.OrdinalIgnoreCase) == true;
        var shortcut = extension?.Equals(".lnk", StringComparison.OrdinalIgnoreCase) == true;
        var url = extension?.Equals(".url", StringComparison.OrdinalIgnoreCase) == true;

        AddItemCommand(menu.PrimaryCommands, "Вырезать", "", () => CopyAsync(paths, cut: true), allFiles, iconOnly: true);
        AddItemCommand(menu.PrimaryCommands, "Копировать", "", () => CopyAsync(paths, cut: false), allFiles, iconOnly: true);
        AddItemCommand(menu.PrimaryCommands, "Переименовать", "", () => RenameIconAsync(icon), selection.Length == 1, iconOnly: true);
        AddItemCommand(menu.PrimaryCommands, "Поделиться", "", () => ShareAsync(paths), allFiles && paths.All(File.Exists), iconOnly: true);
        AddItemCommand(menu.PrimaryCommands, "Удалить", "", () => DeleteAsync(selection), selection.Length > 0, iconOnly: true);

        AddItemCommand(menu.SecondaryCommands, "Открыть", "", () => ViewModel.ActivateAsync(icon));
        if (selection.Length == 1 && icon.IsDesktopFile && path is not null && File.Exists(path) && !executable && !shortcut && !url)
            AddItemCommand(menu.SecondaryCommands, "Открыть с помощью", "", () => OpenWithAsync(path));
        if (path is not null && (executable || shortcut))
        {
            AddItemAction(menu, "Запуск от имени администратора", "", () => ShellTargets.RunAsAdministrator(path));
        }
        if (path is not null)
        {
            AddItemCommand(menu.SecondaryCommands, "Открыть расположение файла", "", () => OpenItemLocationAsync(path, shortcut));
        }
        if (shellItem is not null && (executable || shortcut || icon.ApplicationUserModelId is not null))
        {
            AddItemCommand(menu.SecondaryCommands, "Закрепить на начальном экране", "",
                () => PinWindowsAsync(shellItem, "startpin", "pintostartscreen"));
            AddItemCommand(menu.SecondaryCommands, "Закрепить на панели задач", "",
                () => PinTaskbarAsync(icon, shellItem));
        }
        if (allFiles)
        {
            AddItemCommand(menu.SecondaryCommands, "Сжать в ZIP-файл", "", () => CompressAsync(paths));
            if (paths.Length == 1 && Directory.Exists(paths[0]))
                AddItemCommand(menu.SecondaryCommands, "Вставить в папку", "", () => PasteAsync(paths[0]), HasFileClipboard());
            AddItemCommand(menu.SecondaryCommands, "Дублировать", "", () => DuplicateAsync(paths));
            AddItemCommand(menu.SecondaryCommands, "Создать ярлык", "", () => CreateFileShortcutsAsync(paths));
        }
        if (path is not null)
        {
            AddItemAction(menu, "Копировать как путь", "", () => ShellTargets.CopyToClipboard($"\"{path}\""));
            AddItemAction(menu, "Свойства", "", () => ShellTargets.ShowProperties(path));
        }
        if (!icon.IsDesktopFile)
            AddItemAction(menu, "Убрать из сетки", "", () => ViewModel.Remove(icon));
        if (shellItem is not null)
        {
            menu.SecondaryCommands.Add(new AppBarSeparator());
            AddItemCommand(menu.SecondaryCommands, "Показать дополнительные параметры", "", () => ShowClassicMenuAsync(shellItem));
        }
        return menu;
    }

    private void AddItemAction(CommandBarFlyout menu, string label, string glyph, Action execute) =>
        AddItemCommand(menu.SecondaryCommands, label, glyph, () =>
        {
            execute();
            return Task.CompletedTask;
        });

    private void AddItemCommand(IList<ICommandBarElement> commands, string label, string glyph, Func<Task> execute,
        bool enabled = true, bool iconOnly = false)
    {
        var button = new AppBarButton { Label = label, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        if (iconOnly)
        {
            button.LabelPosition = CommandBarLabelPosition.Collapsed;
            ToolTipService.SetToolTip(button, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        }
        button.Click += async (_, _) => await RunDesktopCommandAsync(execute);
        commands.Add(button);
    }

    private async Task RefreshDesktopAsync()
    {
        await ViewModel.RefreshFilesAsync();
        if (_closed) return;
        foreach (var icon in ViewModel.Icons)
        {
            icon.IconRequested = false;
            icon.IconRevision++;
        }
        if (IconsHost.ItemsPanelRoot is DesktopTilePanel panel)
            panel.UpdateViewport(_gridScroll?.VerticalOffset ?? 0);
        QueueWallpaperRefresh();
        QueueDesktopSort();
    }

    private void AddSortOption(MenuFlyoutSubItem menu, string label, DesktopGridSort sort) =>
        AddToggle(menu.Items, label, _grid.AutoArrange && _grid.Sort == sort,
            () => _ = RunDesktopCommandAsync(() => SortDesktopAsync(sort)));

    private static MenuFlyoutSubItem AddSubmenu(IList<MenuFlyoutItemBase> items, string text, string? glyph = null)
    {
        var item = new MenuFlyoutSubItem { Text = text };
        if (glyph is not null) item.Icon = new FontIcon { Glyph = glyph };
        items.Add(item);
        return item;
    }

    private static void AddToggle(IList<MenuFlyoutItemBase> items, string text, bool selected, Action action)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = selected };
        item.Click += (_, _) => action();
        items.Add(item);
    }

    private void AddCommand(IList<MenuFlyoutItemBase> items, string text, string glyph, Func<Task> action,
        bool enabled = true, string? shortcut = null)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
        if (shortcut is not null) item.KeyboardAcceleratorTextOverride = shortcut;
        item.Click += async (_, _) => await RunDesktopCommandAsync(action);
        items.Add(item);
    }

    private DesktopIconViewModel[] GetSelection() => IconsHost.SelectedItems.OfType<DesktopIconViewModel>().ToArray();

    private static string[] GetFilePaths(IEnumerable<DesktopIconViewModel> selection) =>
        selection.Where(icon => icon.IsDesktopFile).Select(icon => icon.Path).OfType<string>().ToArray();

    private bool HandleGridShortcut(KeyRoutedEventArgs e)
    {
        if (e.Handled || _contextFlyout is not null || _desktopDialog is not null || KeyIsDown(VirtualKey.Menu))
        {
            return false;
        }

        if (KeyIsDown(VirtualKey.Control))
        {
            switch (e.Key)
            {
                case VirtualKey.A:
                    if (_grid.ShowIcons) IconsHost.SelectAll();
                    break;
                case VirtualKey.C: _ = RunDesktopCommandAsync(() => CopyAsync(GetFilePaths(GetSelection()), cut: false)); break;
                case VirtualKey.X: _ = RunDesktopCommandAsync(() => CopyAsync(GetFilePaths(GetSelection()), cut: true)); break;
                case VirtualKey.V: _ = RunDesktopCommandAsync(() => PasteAsync()); break;
                case VirtualKey.Z: UndoGrid(); break;
                default: return false;
            }
        }
        else
        {
            switch (e.Key)
            {
                case VirtualKey.Escape:
                    if (_dragging) Root.ReleasePointerCaptures();
                    ResetGridInteraction();
                    IconsHost.SelectedItems.Clear();
                    break;
                case VirtualKey.F2:
                    if (GetSelection() is [var item])
                        _ = RunDesktopCommandAsync(() => RenameIconAsync(item));
                    break;
                case VirtualKey.Delete:
                    _ = RunDesktopCommandAsync(() => DeleteAsync(GetSelection()));
                    break;
                default: return false;
            }
        }

        e.Handled = true;
        return true;
    }

    private async Task SortDesktopAsync(DesktopGridSort sort, bool remember = true)
    {
        var version = ++_sortVersion;
        var source = ViewModel.Icons.ToArray();
        if (remember)
        {
            _orderBeforeSort = source;
            ChangeGrid(_grid with { Sort = sort, AutoArrange = true });
        }
        DesktopIconViewModel[] ordered;
        if (sort == DesktopGridSort.Layout)
        {
            if (_orderBeforeSort is not { } previous) return;
            var current = source.ToHashSet();
            ordered = previous.Where(current.Contains).Concat(source.Except(previous)).ToArray();
        }
        else
        {
            var entries = source.Select(icon => (Icon: icon, icon.Name, icon.Path)).ToArray();
            ordered = await Task.Run(() =>
            {
                var metadata = entries.Select(entry =>
                {
                    var (size, modified) = ReadSortMetadata(entry.Path, sort);
                    return (entry.Icon, entry.Name, Size: size, Modified: modified,
                        Type: entry.Path is null ? "" : Path.GetExtension(entry.Path));
                });
                var sorted = sort switch
                {
                    DesktopGridSort.Size => metadata.OrderBy(entry => entry.Size),
                    DesktopGridSort.Type => metadata.OrderBy(entry => entry.Type, StringComparer.CurrentCultureIgnoreCase),
                    DesktopGridSort.Modified => metadata.OrderByDescending(entry => entry.Modified),
                    _ => metadata.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase),
                };
                return sorted.ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(entry => entry.Icon).ToArray();
            });
        }

        if (_closed || version != _sortVersion || !remember && sort != DesktopGridSort.Layout && !_grid.AutoArrange) return;
        _applyingSort = true;
        try
        {
            for (var index = 0; index < ordered.Length; index++)
            {
                var oldIndex = ViewModel.Icons.IndexOf(ordered[index]);
                if (oldIndex >= 0 && oldIndex != index) ViewModel.Icons.Move(oldIndex, index);
            }
        }
        finally
        {
            _applyingSort = false;
            ConfigureGrid();
        }
    }

    private static (long Size, DateTime Modified) ReadSortMetadata(string? path, DesktopGridSort sort)
    {
        if (path is null || sort is not (DesktopGridSort.Size or DesktopGridSort.Modified)) return default;
        try
        {
            var file = new FileInfo(path);
            if (file.Exists) return (file.Length, file.LastWriteTime);
            if (Directory.Exists(path)) return (0, Directory.GetLastWriteTime(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine(exception.Message);
        }
        return default;
    }
}
