using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;

namespace GlazeShell.App;

/// <summary>
/// Окно Explorer (E1/E2): сайдбар с избранным и дисками, сетка иконок или список с колонками,
/// навигация по истории.
/// </summary>
/// <remarks>
/// Это обычное окно приложения, а не оверлей: ему нужны фокус, запись в панели задач и
/// системное меню, поэтому оно не собирается из регионов, как dock и верхняя панель.
/// </remarks>
public sealed partial class ExplorerWindow : Window
{
    private const int DefaultWidth = 1120;
    private const int DefaultHeight = 720;

    private readonly ThemeApplicator _themes;
    private readonly ISettingsManager _settings;
    private readonly IDisposable _settingsChanged;
    private readonly IFilePreviewReader _previewReader;

    /// <summary>Открытая карточка Quick Preview (B2); закрывается вместе с проводником.</summary>
    private PreviewWindow? _preview;

    public ExplorerWindow(
        IFileSystemBrowser browser,
        ISettingsManager settings,
        IEventManager events,
        ThemeApplicator themes,
        IFilePreviewReader previewReader,
        string? startPath)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(events);

        _themes = themes ?? throw new ArgumentNullException(nameof(themes));
        _settings = settings;
        _previewReader = previewReader ?? throw new ArgumentNullException(nameof(previewReader));

        ViewModel = new ExplorerViewModel(browser, settings, DispatcherQueue);

        InitializeComponent();

        Title = "Проводник Glaze Shell";

        _themes.ApplyFromSettings(Root);
        _themes.ApplyTitleBar(this);
        var applied = settings.GetSettings();
        _settingsChanged = events.Subscribe<SettingsChanged>(changed =>
        {
            void Refresh()
            {
                var current = settings.GetSettings();
                var impact = Core.Settings.SettingsImpacts.Between(applied, current);
                applied = current;
                if (!impact.HasFlag(Core.Settings.SettingsImpact.Palette)) return;
                _themes.ApplyFromSettings(Root);
                _themes.ApplyTitleBar(this);
            }
            if (DispatcherQueue.HasThreadAccess) Refresh();
            else _ = DispatcherQueue.TryEnqueue(Refresh);
        });

        // Значки запрашиваются в пикселях отображения: масштаб известен только после загрузки
        // корневого элемента, когда XamlRoot уже связан с окном.
        Root.Loaded += (_, _) => ViewModel.SetIconScale(Root.XamlRoot?.RasterizationScale ?? 1.0);

        AppWindow.Resize(new SizeInt32(DefaultWidth, DefaultHeight));

        Activated += OnActivated;
        Closed += OnClosed;

        _ = StartAsync(startPath);
    }

    public ExplorerViewModel ViewModel { get; }

    private void OnAppearanceClick(object sender, RoutedEventArgs args)
    {
        if (sender is MenuFlyoutItem { Tag: string mode } &&
            GlazeShell.Core.Models.ThemeModeExtensions.TryParse(mode, out var themeMode))
        {
            _settings.SetSettings(GlazeShell.Core.Settings.UserSettingsEditor.With(
                _settings.GetSettings(), themeMode: themeMode));
        }
    }

    private async Task StartAsync(string? path)
    {
        try
        {
            await ViewModel.InitializeAsync(path).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Explorer: initialization failed. {exception}");
            ViewModel.ReportInitializationFailure();
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        // Подключённый диск должен появиться в сайдбаре без перезапуска окна.
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            ViewModel.RefreshSidebar();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Activated -= OnActivated;
        Closed -= OnClosed;
        _settingsChanged.Dispose();

        // Карточка предпросмотра не должна пережить окно, из которого открыта.
        _preview?.Close();
        _preview = null;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) => _ = ViewModel.GoBackAsync();

    private void OnForwardClick(object sender, RoutedEventArgs e) => _ = ViewModel.GoForwardAsync();

    private void OnUpClick(object sender, RoutedEventArgs e) => _ = ViewModel.GoUpAsync();

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = ViewModel.RefreshAsync();

    private void OnSortDirectionClick(object sender, RoutedEventArgs e) => ViewModel.ToggleSortDirection();

    private void OnAddFavoriteClick(object sender, RoutedEventArgs e) =>
        ViewModel.AddFavorite(ViewModel.CurrentPath);

    private void OnRemoveFavoriteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ExplorerSidebarItemViewModel item)
        {
            ViewModel.RemoveFavorite(item.Path);
        }
    }

    private void OnSidebarItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ExplorerSidebarItemViewModel item)
        {
            _ = ViewModel.NavigateAsync(item.Path);
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ExplorerItemViewModel item)
        {
            _ = ViewModel.OpenItemAsync(item);
        }
    }

    /// <summary>
    /// Правая кнопка по элементу папки: обычные действия проводника. Открытие и свойства
    /// выполняет оболочка Windows, поэтому меню не зависит от типа файла и его обработчика.
    /// </summary>
    private void OnItemsRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            VisualTreeSearch.FindDataContext<ExplorerItemViewModel>(source) is not { } item)
        {
            return;
        }

        if (sender is ListViewBase list)
        {
            list.SelectedItem = item;
        }

        e.Handled = true;

        var flyout = new MenuFlyout();

        var open = new MenuFlyoutItem { Text = "Открыть" };
        open.Click += (_, _) => _ = ViewModel.OpenItemAsync(item);
        flyout.Items.Add(open);

        if (item.IsFolder)
        {
            var newWindow = new MenuFlyoutItem { Text = "Открыть в новом окне" };
            newWindow.Click += (_, _) => NewWindowRequested?.Invoke(this, item.FullPath);
            flyout.Items.Add(newWindow);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var copyPath = new MenuFlyoutItem { Text = "Копировать путь" };
        copyPath.Click += (_, _) => CopyPath(item.FullPath);
        flyout.Items.Add(copyPath);

        var showInExplorer = new MenuFlyoutItem { Text = "Показать в проводнике Windows" };
        showInExplorer.Click += (_, _) => ShellTargets.ShowInExplorer(item.FullPath);
        flyout.Items.Add(showInExplorer);

        var properties = new MenuFlyoutItem { Text = "Свойства" };
        properties.Click += (_, _) => ShellTargets.ShowProperties(item.FullPath);
        flyout.Items.Add(properties);

        if (sender is UIElement target)
        {
            flyout.ShowAt(target, new FlyoutShowOptions { Position = e.GetPosition(target) });
        }
    }

    /// <summary>Кладёт путь в буфер обмена; сбой буфера не должен ронять проводник.</summary>
    private static void CopyPath(string path)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(path);
            Clipboard.SetContent(package);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            Trace.WriteLine($"GlazeShell.Explorer: copying '{path}' failed. {exception}");
        }
    }

    private void OnItemsKeyDown(object sender, KeyRoutedEventArgs e)    {
        if (sender is not ListViewBase list || list.SelectedItem is not ExplorerItemViewModel item)
        {
            return;
        }

        // Пробел — Quick Preview (B2), Enter — открыть элемент; обе клавиши работают
        // и в сетке иконок, и в списке.
        if (e.Key == VirtualKey.Space)
        {
            e.Handled = true;
            ShowPreview(item);
            return;
        }

        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;

        _ = ViewModel.OpenItemAsync(item);
    }

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        var item = IconView.SelectedItem as ExplorerItemViewModel ?? ItemsList.SelectedItem as ExplorerItemViewModel;

        if (item is not null)
        {
            ShowPreview(item);
        }
    }

    /// <summary>
    /// Показывает карточку предпросмотра для выбранного элемента. Прежнее окно закрывается:
    /// в системе должна быть только одна карточка на проводник.
    /// </summary>
    private void ShowPreview(ExplorerItemViewModel item)
    {
        _preview?.Close();

        _preview = new PreviewWindow(_previewReader, item.FullPath, _themes);
        _preview.Closed += (_, _) => _preview = null;
        _preview.Activate();
    }

    /// <summary>
    /// Просят открыть папку в отдельном окне проводника Glaze Shell. Решение об окне
    /// принимает приложение: одному проводнику незачем знать про остальные.
    /// </summary>
    public event EventHandler<string>? NewWindowRequested;
}
