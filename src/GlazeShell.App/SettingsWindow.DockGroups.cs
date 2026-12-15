using System.ComponentModel;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;
using ShellApp = GlazeShell.Core.Models.Application;

namespace GlazeShell.App;

public sealed partial class SettingsWindow
{
    private bool _editingDockGroups;

    private async void OnEditDockGroupsClick(object sender, RoutedEventArgs args)
    {
        if (_editingDockGroups || _appCatalog is null || Root.XamlRoot is null) return;
        _editingDockGroups = true;
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var apps = await _appCatalog.DiscoverAsync();
            if (Root.XamlRoot is null) return;
            await EditDockGroupsAsync(apps);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            System.Diagnostics.Trace.WriteLine("GlazeShell: could not open the Dock group editor.");
            if (Root.XamlRoot is { } root)
            {
                var error = new ContentDialog
                {
                    XamlRoot = root, Title = "Группы Dock", Content = "Не удалось открыть редактор. Попробуй ещё раз.",
                    CloseButtonText = "Закрыть",
                };
                await error.ShowAsync();
            }
        }
        finally
        {
            _editingDockGroups = false;
            button.IsEnabled = true;
        }
    }

    private async Task EditDockGroupsAsync(IReadOnlyList<ShellApp> apps)
    {
        var list = _groupSettings.GetSettings().DockAppGroups.Select(group => new GroupDraft(group)).ToList();
        var catalog = apps.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .DistinctBy(app => app.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var names = catalog.ToDictionary(app => app.Id, app => app.Name, StringComparer.OrdinalIgnoreCase);
        var groupPicker = new ComboBox { DisplayMemberPath = nameof(GroupDraft.Name), PlaceholderText = "Выбери плашку", MinWidth = 180 };
        var name = new TextBox { Header = "Название", MaxLength = DockAppGroup.MaxName, MinWidth = 170 };
        var side = new ComboBox { Header = "Сторона", ItemsSource = new[] { "Слева", "Справа" }, MinWidth = 105 };
        var search = new TextBox { PlaceholderText = "Найти приложение", MaxLength = 100 };
        var add = new Button { Content = "＋ Плашка" };
        var remove = new Button { Content = "Удалить" };
        var moveUp = new Button { Content = "↑" };
        var moveDown = new Button { Content = "↓" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(moveUp, "Раньше на выбранной стороне");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(moveDown, "Позже на выбранной стороне");
        ToolTipService.SetToolTip(moveUp, "Раньше на выбранной стороне");
        ToolTipService.SetToolTip(moveDown, "Позже на выбранной стороне");
        var addFolder = new Button { Content = "Выбрать папку…" };
        var addFiles = new Button { Content = "Выбрать файлы…" };
        var openFolder = new CheckBox
        {
            Content = new TextBlock { Text = "Показывать содержимое папки при открытии", TextWrapping = TextWrapping.Wrap },
        };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        var installed = new ListView { Height = 175, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            DisplayMemberPath = nameof(GroupEntry.Label) };
        var members = new ListView { Height = 175, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            DisplayMemberPath = nameof(GroupEntry.Label) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(installed, "Выбрать приложение для группы");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(members, "Выбрать элемент, чтобы убрать из группы");

        var editor = new StackPanel { Spacing = 9 };
        editor.Children.Add(Row(name, side));
        editor.Children.Add(Row(new TextBlock { Text = "Порядок", VerticalAlignment = VerticalAlignment.Center }, moveUp, moveDown));
        editor.Children.Add(Row(addFolder, addFiles));
        editor.Children.Add(openFolder);
        editor.Children.Add(search);
        var lists = new Grid { ColumnSpacing = 12 };
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var sources = new StackPanel { Spacing = 4 };
        sources.Children.Add(new TextBlock { Text = "Добавить приложение" });
        sources.Children.Add(installed);
        var selected = new StackPanel { Spacing = 4 };
        selected.Children.Add(new TextBlock { Text = "В группе · нажми, чтобы убрать" });
        selected.Children.Add(members);
        Grid.SetColumn(selected, 1);
        lists.Children.Add(sources);
        lists.Children.Add(selected);
        editor.Children.Add(lists);

        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(Row(groupPicker, add, remove));
        root.Children.Add(editor);
        root.Children.Add(status);

        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot, Title = "Нижние плашки: приложения и папки",
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Сохранить", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Primary,
        };
        var updating = false;
        GroupDraft? current = null;

        void RefreshLists()
        {
            if (current is null) return;
            openFolder.IsEnabled = current.Folders.Count == 1 && current.AppIds.Count == 0;
            openFolder.IsChecked = openFolder.IsEnabled && current.OpenFolderDirectly;
            var term = search.Text.Trim();
            installed.ItemsSource = catalog.Where(app => !current.AppIds.Contains(app.Id, StringComparer.OrdinalIgnoreCase) &&
                app.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).Take(100)
                .Select(app => new GroupEntry(app.Id, app.Name, false)).ToArray();
            members.ItemsSource = current.Folders.Select(path => new GroupEntry(path, "📁  " + FolderLabel(path), true))
                .Concat(current.AppIds.Select(id => new GroupEntry(id, DockAppGroup.LocalEntryPath(id) is { } path ? DockAppGroup.LocalEntryLabel(path) : names.GetValueOrDefault(id, "Недоступное приложение"), false)))
                .ToArray();
        }

        void ReloadGroup()
        {
            current = groupPicker.SelectedItem as GroupDraft;
            updating = true;
            editor.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
            remove.IsEnabled = current is not null;
            RefreshMoveButtons();
            name.Text = current?.Name ?? "";
            side.SelectedIndex = current?.Side == DockGroupSide.Right ? 1 : 0;
            status.Text = current is null ? "Добавь первую плашку для рабочего стола." :
                "Добавляй приложения, файлы и папки. Изменения применяются после сохранения.";
            RefreshLists();
            updating = false;
        }

        void SelectGroup(GroupDraft? group)
        {
            groupPicker.ItemsSource = list.ToArray();
            groupPicker.SelectedItem = group;
            ReloadGroup();
        }

        groupPicker.SelectionChanged += (_, _) => ReloadGroup();
        name.TextChanged += (_, _) => { if (!updating && current is { } draft) draft.Name = name.Text; };
        side.SelectionChanged += (_, _) =>
        {
            if (updating || current is not { } draft) return;
            draft.Side = side.SelectedIndex == 1 ? DockGroupSide.Right : DockGroupSide.Left;
            RefreshMoveButtons();
        };
        int Neighbor(GroupDraft draft, int direction)
        {
            for (var index = list.IndexOf(draft) + direction; index >= 0 && index < list.Count; index += direction)
                if (list[index].Side == draft.Side) return index;
            return -1;
        }
        void RefreshMoveButtons()
        {
            moveUp.IsEnabled = current is { } draft && Neighbor(draft, -1) >= 0;
            moveDown.IsEnabled = current is { } selectedDraft && Neighbor(selectedDraft, 1) >= 0;
        }
        void Move(int direction)
        {
            if (current is not { } draft) return;
            var target = Neighbor(draft, direction);
            if (target < 0) return;
            var source = list.IndexOf(draft);
            (list[source], list[target]) = (list[target], list[source]);
            SelectGroup(draft);
        }
        moveUp.Click += (_, _) => Move(-1);
        moveDown.Click += (_, _) => Move(1);
        search.TextChanged += (_, _) => RefreshLists();
        openFolder.Click += (_, _) =>
        {
            if (!updating && current is { } draft) draft.OpenFolderDirectly = openFolder.IsChecked == true;
        };
        addFiles.Click += async (_, _) =>
        {
            if (current is not { } draft) return;
            addFiles.IsEnabled = false;
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
                picker.FileTypeFilter.Add("*");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var files = await picker.PickMultipleFilesAsync();
                if (!list.Contains(draft)) return;
                foreach (var file in files)
                {
                    if (draft.AppIds.Count >= DockAppGroup.MaxApps) break;
                    if (DockAppGroup.LocalEntryId(file.Path) is { } id && !draft.AppIds.Contains(id, StringComparer.OrdinalIgnoreCase))
                        draft.AppIds.Add(id);
                }
                RefreshLists();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { status.Text = "Не удалось выбрать файлы."; }
            finally { addFiles.IsEnabled = true; }
        };
        add.Click += (_, _) =>
        {
            var draft = new GroupDraft(new DockAppGroup(Guid.NewGuid(), "Новая плашка", DockGroupSide.Left));
            list.Add(draft);
            SelectGroup(draft);
            name.Focus(FocusState.Programmatic);
            name.SelectAll();
        };
        remove.Click += (_, _) =>
        {
            if (current is not { } draft) return;
            var index = list.IndexOf(draft);
            list.RemoveAt(index);
            SelectGroup(list.ElementAtOrDefault(Math.Min(index, list.Count - 1)));
        };
        installed.ItemClick += (_, args) =>
        {
            if (current is not { } draft || args.ClickedItem is not GroupEntry item) return;
            if (draft.AppIds.Count >= DockAppGroup.MaxApps) { status.Text = "В этой группе уже 48 приложений или файлов."; return; }
            draft.AppIds.Add(item.Id);
            RefreshLists();
        };
        members.ItemClick += (_, args) =>
        {
            if (current is not { } draft || args.ClickedItem is not GroupEntry item) return;
            _ = (item.Folder ? draft.Folders : draft.AppIds).Remove(item.Id);
            RefreshLists();
        };
        addFolder.Click += async (_, _) =>
        {
            if (current is not { } draft) return;
            if (draft.Folders.Count >= DockAppGroup.MaxFolders) { status.Text = "В этой группе уже восемь папок."; return; }
            addFolder.IsEnabled = false;
            try
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
                picker.FileTypeFilter.Add("*");
                InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
                var folder = await picker.PickSingleFolderAsync();
                if (folder is null || !list.Contains(draft)) return;
                if (!DockAppGroup.IsFolderPath(folder.Path)) { status.Text = "Выбери локальную папку Windows."; return; }
                if (!draft.Folders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase))
                    draft.Folders.Add(folder.Path);
                RefreshLists();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { status.Text = "Не удалось выбрать папку."; }
            finally { addFolder.IsEnabled = true; }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (list.Any(group => string.IsNullOrWhiteSpace(group.Name) || group.Name.Any(char.IsControl)))
            {
                args.Cancel = true;
                status.Text = "У каждой группы должно быть название.";
                return;
            }

            try
            {
                var groups = list.Select(group => new DockAppGroup(group.Id, group.Name, group.Side, group.AppIds, group.Folders, group.OpenFolderDirectly)).ToArray();
                var current = _groupSettings.GetSettings();
                _groupSettings.SetSettings(UserSettingsEditor.With(current, dockAppGroups: groups,
                    dockGroupsEnabled: current.DockAppGroups.Count == 0 && groups.Length != 0 ? true : null));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            {
                args.Cancel = true;
                status.Text = "Не удалось сохранить группы.";
            }
        };

        SelectGroup(list.FirstOrDefault());
        _ = await dialog.ShowAsync();
    }

    internal static string FolderLabel(string path)
    {
        var name = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private static StackPanel Row(params UIElement[] elements)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var element in elements) row.Children.Add(element);
        return row;
    }

    private sealed record GroupEntry(string Id, string Label, bool Folder);

    private sealed class GroupDraft(DockAppGroup group) : INotifyPropertyChanged
    {
        private string _name = group.Name;
        public string Name
        {
            get => _name;
            set
            {
                if (_name == value) return;
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }
        internal Guid Id { get; } = group.Id;
        internal DockGroupSide Side { get; set; } = group.Side;
        internal List<string> AppIds { get; } = [.. group.AppIds];
        internal List<string> Folders { get; } = [.. group.Folders];
        internal bool OpenFolderDirectly { get; set; } = group.OpenFolderDirectly;
        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
