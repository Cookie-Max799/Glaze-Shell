using GlazeShell.App.Theming;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Data.Persistence;
using GlazeShell.Windows.Applications;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using AppInfo = GlazeShell.Core.Models.Application;

namespace GlazeShell.App;

public sealed partial class QuickAccessWindow
{
    private readonly QuickAccessStore _store = null!;
    private readonly IApplicationManager _applications = null!;
    private readonly IApplicationLauncher _launcher = null!;
    private readonly IWindowManager _windows = null!;
    private QuickAccessLayout _layout = new([]);
    private AppInfo[] _catalog = [];
    private AppInfo? _selected;
    private bool _loaded;
    private bool _readOnly;
    private int? _editSlot;
    private int _viewVersion;
    internal bool RunningMode { get; private set; }

    internal QuickAccessWindow(ThemeApplicator themes, IApplicationManager applications,
        IApplicationLauncher launcher, IWindowManager windows, string dataDirectory) : this(themes)
    {
        _applications = applications;
        _launcher = launcher;
        _windows = windows;
        _store = new QuickAccessStore(dataDirectory);
    }

    internal async Task OpenAsync(int x, int y, int left, int width, double scale, bool running)
    {
        var version = ++_viewVersion;
        RunningMode = running;
        ShelfPinButton.Visibility = ShelfResetButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        if (running) ShelfGrip.IsHitTestVisible = false;
        _editSlot = null;
        ShelfToolbar.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        Heading.Text = running ? "Активные приложения" : "Активное окно";
        Subtitle.Text = running ? "" : "Выбери слот для предпросмотра окна или сайта.";
        Subtitle.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        Rows.Children.Clear();
        Feedback.Text = "";
        if (!_loaded && !running)
        {
            (_layout, _readOnly) = _store.Load();
            _loaded = true;
        }

        if (running)
        {
            StopShelfPreview();
            Editor.Visibility = PreviewPane.Visibility = Visibility.Collapsed;
            Rows.Visibility = Visibility.Visible;
            AddHint("Загрузка открытых окон…");
        }
        else
        {
            RenderShelf();
            if (_readOnly) Feedback.Text = "Не удалось прочитать слоты. Исходный файл сохранён.";
        }

        await ShowNearIconAsync(x, y, left, width, scale);
        if (!CurrentShelfView(version, running)) return;
        try
        {
            if (running)
            {
                var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var applications = await Task.Run(() => RunningAppsLayout.Build(_windows.GetWindows(), Environment.ProcessId, windowsDirectory));
                if (!CurrentShelfView(version, running)) return;
                try
                {
                    var catalog = await _applications.DiscoverAsync();
                    if (!CurrentShelfView(version, running)) return;
                    var paths = await Task.Run(() => ProcessInspector.RunningCatalogPaths(catalog
                        .Where(app => !app.IsSystemApplication && app.ExecutablePath is { } path &&
                            RunningAppsLayout.IncludeApplicationPath(path, windowsDirectory))
                        .Select(app => app.ExecutablePath!)));
                    applications = RunningAppsLayout.AddBackground(applications, catalog, paths, windowsDirectory);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                {
                    // Open user windows remain useful if catalog discovery is unavailable.
                }
                if (CurrentShelfView(version, running)) RenderRunningApps(applications);
            }
            else
            {
                await ActivateShelfSelectionAsync();
                var catalog = await _applications.DiscoverAsync();
                if (!CurrentShelfView(version, running)) return;
                _catalog = catalog.Where(app => app.IsLaunchable).OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                if (CurrentSlot is { Entry.IsWebsite: false }) await ActivateShelfSelectionAsync();
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!CurrentShelfView(version, running)) return;
            if (running) { Rows.Children.Clear(); AddHint("Не удалось получить список окон."); }
            else Feedback.Text = "Не удалось прочитать список приложений.";
        }
    }

    private bool CurrentShelfView(int version, bool running) =>
        !_closed && IsOpenOrOpening && RunningMode == running && _viewVersion == version;

    private WindowInfo[] RunningWindows()
    {
        var ownPid = Environment.ProcessId;
        var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return _windows.GetWindows().Where(window => QuickAccessEntry.IncludeRunningWindow(window, ownPid, system))
            .OrderByDescending(window => window.IsForeground).Take(48).ToArray();
    }

    private QuickAccessSlot? CurrentSlot => _editSlot is not null ? null : _layout.Slots.FirstOrDefault(slot => slot.Number == _layout.SelectedSlot);

    private bool StoreShelf(QuickAccessLayout layout)
    {
        if (_readOnly)
        {
            Feedback.Text = "Слоты доступны только для чтения.";
            return false;
        }
        try
        {
            _store.Save(layout);
            _layout = layout;
            Feedback.Text = "";
            return true;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { Feedback.Text = "Не удалось сохранить слоты."; return false; }
    }

    private void OnPanelKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        if (IsFullScreen) SetFullScreen(false);
        else if (_editSlot is not null) OnCancelShelfEdit(sender, e);
        else if (_previewOnly) SetPreviewOnly(false);
        else ClosePanel();
    }

    private void OnAppSearch(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _selected = null;
        var query = sender.Text.Trim();
        sender.ItemsSource = query.Length == 0 ? Array.Empty<AppInfo>() : _catalog.Where(app =>
            app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(12).ToArray();
    }

    private void OnAppChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) =>
        _selected = args.SelectedItem as AppInfo;

    private void OnPinApp(object sender, RoutedEventArgs e)
    {
        var input = AppPicker.Text.Trim();
        var app = _selected ?? _catalog.FirstOrDefault(candidate => string.Equals(candidate.Name, input, StringComparison.OrdinalIgnoreCase));
        if (app is null) { Feedback.Text = "Выбери приложение из списка."; return; }
        if (_editSlot is { } number)
            PinSlot(new(number, new(CompactText(app.Name, 80), app.Id, false), app.ExecutablePath));
    }

    private void OnPinWebsite(object sender, RoutedEventArgs e)
    {
        if (QuickAccessEntry.ParseWebsite(Address.Text) is not { } site)
        {
            Feedback.Text = "Введи полный HTTP- или HTTPS-адрес.";
            return;
        }
        var name = site.Host.Equals("mail.google.com", StringComparison.OrdinalIgnoreCase) ? "Gmail" : site.Host;
        if (_editSlot is not { } number) return;
        var entry = new QuickAccessEntry(CompactText(name, 80), site.AbsoluteUri, true);
        var previous = _layout.Slots.FirstOrDefault(slot => slot.Number == number);
        PinSlot(previous?.EditWebsite(entry) ?? new(number, entry, WebsiteSessionId: Guid.NewGuid()));
    }

    private static string CompactText(string value, int maxLength)
    {
        var clean = new string(value.Where(character => !char.IsControl(character)).Take(maxLength).ToArray()).Trim();
        return clean.Length == 0 ? "Окно приложения" : clean;
    }

    private SolidColorBrush Color(string key) => (SolidColorBrush)Root.Resources[key];
    private void AddHint(string text) => Rows.Children.Add(new TextBlock
        { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Color("GlazePopoverSecondary") });
}
