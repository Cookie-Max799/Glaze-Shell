using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Applications;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using AppInfo = GlazeShell.Core.Models.Application;

namespace GlazeShell.App;

public sealed partial class TopBarWindow
{
    private IWindowManager? _stripWindowManager;
    private IApplicationLauncher? _stripLauncher;
    private IApplicationManager? _stripCatalogService;
    private static readonly string StripWindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private IReadOnlyDictionary<string, AppInfo> _stripCatalog = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
    private string[] _stripExecutablePaths = [];
    private IReadOnlySet<string> _stripBackground = new HashSet<string>();
    private string[] _stripVisible = [];
    private Dictionary<string, RunningAppGroup> _stripItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IconPixels?> _stripArt = new(StringComparer.OrdinalIgnoreCase);
    private const int StripIconDips = 12;
    private readonly Dictionary<string, Button> _stripIconButtons = new(StringComparer.OrdinalIgnoreCase);
    private XamlRoot? _stripXamlRoot;
    private int _stripRasterEdge = StripIconDips;
    private DispatcherQueueTimer? _stripTimer;
    private SolidColorBrush _stripInk = null!;
    private long _stripColorToken;
    private long _nextStripCatalog;
    private long _nextStripBackground;
    private bool _stripRefreshing;
    private bool _stripOverflow;
    private MenuFlyout? _runningAppMenu;

    private void InitializeRunningAppsStrip(IApplicationManager catalog, IApplicationLauncher launcher, IWindowManager windows)
    {
        _stripWindowManager = windows;
        _stripLauncher = launcher;
        _stripCatalogService = catalog;
        _stripInk = (SolidColorBrush)Root.Resources["GlazeBarAppIconBrush"];
        ViewModel.SetAppIconInk(_stripInk.Color);
        _stripColorToken = _stripInk.RegisterPropertyChangedCallback(SolidColorBrush.ColorProperty, (_, _) =>
        {
            ViewModel.SetAppIconInk(_stripInk.Color);
            RepaintStripIcons();
        });
        _stripTimer = DispatcherQueue.CreateTimer();
        _stripTimer.Interval = TimeSpan.FromSeconds(2);
        _stripTimer.Tick += (_, _) => _ = RefreshRunningAppsStripAsync();
        Root.Loaded += (_, _) =>
        {
            if (_stripXamlRoot is null && Root.XamlRoot is { } visualRoot)
            {
                _stripXamlRoot = visualRoot;
                visualRoot.Changed += OnStripXamlRootChanged;
                UpdateStripRasterEdge();
            }
            _stripTimer?.Start();
            _ = RefreshRunningAppsStripAsync();
        };
    }

    private void StopRunningAppsStrip()
    {
        _stripTimer?.Stop();
        if (_stripXamlRoot is { } visualRoot) visualRoot.Changed -= OnStripXamlRootChanged;
        _runningAppMenu?.Hide();
        _stripInk.UnregisterPropertyChangedCallback(SolidColorBrush.ColorProperty, _stripColorToken);
    }

    private async Task RefreshRunningAppsStripAsync()
    {
        if (_closed || _stripRefreshing || _stripWindowManager is not { } windows || _stripCatalogService is not { } catalog)
            return;
        _stripRefreshing = true;
        try
        {
            var now = Environment.TickCount64;
            var open = await Task.Run(() => RunningAppsLayout.Build(windows.GetWindows(), Environment.ProcessId, StripWindowsDirectory));
            if (_closed) return;
            if (now >= _nextStripCatalog)
            {
                _nextStripCatalog = now + 60_000;
                try
                {
                    var discovered = await catalog.DiscoverAsync();
                    if (_closed) return;
                    _stripCatalog = RunningAppsLayout.IndexCatalog(discovered, StripWindowsDirectory);
                    _stripExecutablePaths = _stripCatalog.Keys.ToArray();
                    _nextStripBackground = now;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
            }
            if (_closed) return;
            if (now >= _nextStripBackground)
            {
                _nextStripBackground = now + 8_000;
                var paths = _stripExecutablePaths;
                _stripBackground = await Task.Run(() => ProcessInspector.RunningCatalogPaths(paths));
            }
            if (_closed) return;

            var current = RunningAppsLayout.AddBackground(open, _stripCatalog, _stripBackground)
                .OrderBy(AppStripName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(app => app.Key, StringComparer.OrdinalIgnoreCase).ToArray();
            _stripItems = current.ToDictionary(app => app.Key, StringComparer.OrdinalIgnoreCase);
            if (_runningAppMenu is not null) return;

            var available = (Layout.ActualWidth - OverviewRightGroup.ActualWidth - 360) / 22;
            var capacity = Math.Clamp((int)available, 2, 8);
            var overflow = current.Length > capacity;
            var visible = current.Take(overflow ? capacity - 1 : capacity).Select(app => app.Key).ToArray();
            if (_stripOverflow != overflow || !_stripVisible.SequenceEqual(visible, StringComparer.OrdinalIgnoreCase))
                DrawRunningAppsStrip(visible, overflow);

            var required = visible.Where(key => !_stripArt.ContainsKey(key)).ToArray();
            if (required.Length == 0) return;
            var assets = await Task.Run(() => required.Select(key => (Key: key, Pixels: ShellIconProvider.TryGetIcon(key, 64))).ToArray());
            if (_closed) return;
            foreach (var (key, pixels) in assets)
            {
                if (_stripArt.Count >= 128)
                    foreach (var old in _stripArt.Keys.Where(path => !_stripIconButtons.ContainsKey(path)).Take(32).ToArray())
                        _stripArt.Remove(old);
                _stripArt[key] = pixels;
                if (_stripIconButtons.TryGetValue(key, out var button)) PaintStripIcon(key, button);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
        finally { _stripRefreshing = false; }
    }

    private static string AppStripName(RunningAppGroup group) => group.App?.Name ??
        (group.Windows.Count > 0 ? group.Windows[0].ProcessName ?? group.Windows[0].Title : "Приложение");

    private void DrawRunningAppsStrip(string[] visible, bool overflow)
    {
        _stripVisible = visible;
        _stripOverflow = overflow;
        _stripIconButtons.Clear();
        RunningAppsStrip.Children.Clear();
        foreach (var key in visible)
        {
            var name = AppStripName(_stripItems[key]);
            var button = MakeStripButton(name, new FontIcon
            {
                Glyph = "\uECAA", FontSize = 9, Foreground = _stripInk,
            });
            _stripIconButtons[key] = button;
            PaintStripIcon(key, button);
            button.Click += async (_, _) => await OnStripAppClickAsync(key, button);
            button.ContextRequested += (_, args) =>
            {
                if (_stripItems.TryGetValue(key, out var group))
                {
                    args.Handled = true;
                    ShowStripAppMenu(button, group, chooserOnly: false);
                }
            };
            RunningAppsStrip.Children.Add(button);
        }
        if (overflow)
        {
            var more = MakeStripButton("Остальные активные приложения", new FontIcon
                { Glyph = "\uE712", FontSize = 12, Foreground = _stripInk });
            more.Click += (_, _) => ToggleQuickAccess(true, more);
            RunningAppsStrip.Children.Add(more);
        }
        RunningAppsPill.Visibility = visible.Length == 0 && !overflow ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button MakeStripButton(string name, FrameworkElement content)
    {
        var control = new Button
        {
            Width = 22,
            Height = 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Style = (Style)Root.Resources["TopBarActionStyle"],
            Content = content,
        };
        AutomationProperties.SetName(control, name);
        var tooltip = new ToolTip
        {
            Style = (Style)Root.Resources["TopBarTooltipStyle"],
            Opacity = 0,
            Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis },
        };
        tooltip.Opened += OnAdaptiveTooltipOpened;
        tooltip.Closed += OnAdaptiveTooltipClosed;
        ToolTipService.SetToolTip(control, tooltip);
        return control;
    }

    private void OnStripXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateStripRasterEdge();

    private void UpdateStripRasterEdge()
    {
        var scale = _stripXamlRoot?.RasterizationScale ?? 1;
        var edge = Math.Clamp((int)Math.Round(StripIconDips * scale), 1, 128);
        if (_stripRasterEdge == edge) return;
        _stripRasterEdge = edge;
        RepaintStripIcons();
    }

    private void RepaintStripIcons()
    {
        foreach (var (key, button) in _stripIconButtons) PaintStripIcon(key, button);
    }

    private void PaintStripIcon(string key, Button button)
    {
        if (!_stripArt.TryGetValue(key, out var pixels) || pixels is null) return;
        var source = IconBitmap.CreateCompactMonochrome(pixels, _stripRasterEdge, _stripInk.Color);
        if (source is null) return;
        if (button.Content is Image image) image.Source = source;
        else button.Content = new Image
        {
            Width = StripIconDips,
            Height = StripIconDips,
            Source = source,
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
        };
    }

    private async Task OnStripAppClickAsync(string key, Button anchor)
    {
        if (!_stripItems.TryGetValue(key, out var group)) return;
        if (group.Windows.Count > 1)
        {
            ShowStripAppMenu(anchor, group, chooserOnly: true);
            return;
        }
        if (group.Windows.Count == 1)
        {
            var window = group.Windows[0];
            if (ValidatedStripWindow(window) is not { } current || _stripWindowManager is not { } manager) return;
            if (manager.GetForegroundWindow()?.Id == current.Id && current.State != WindowState.Minimized)
                manager.MinimizeWindow(current.Id);
            else
                manager.FocusWindow(current.Id);
        }
        else if (group.App is { } app) await LaunchStripAppAsync(app.Id);
    }

    private WindowInfo? ValidatedStripWindow(WindowInfo original)
    {
        var current = _stripWindowManager?.GetWindow(original.Id);
        return current is not null && current.ProcessId == original.ProcessId &&
            string.Equals(current.ExecutablePath, original.ExecutablePath, StringComparison.OrdinalIgnoreCase) ? current : null;
    }

    private async Task LaunchStripAppAsync(string id)
    {
        if (_stripLauncher is not { } launcher) return;
        try { await launcher.LaunchAsync(id); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { }
    }

    private void ShowStripAppMenu(Button anchor, RunningAppGroup group, bool chooserOnly)
    {
        _runningAppMenu?.Hide();
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Bottom };
        if (group.Windows.Count == 1 && !chooserOnly)
        {
            var window = group.Windows[0];
            AddItem(menu.Items, "Показать окно", window, (manager, id) => manager.FocusWindow(id));
            AddItem(menu.Items, "Свернуть окно", window, (manager, id) => manager.MinimizeWindow(id));
            AddItem(menu.Items, "Закрыть окно", window, (manager, id) => manager.CloseWindow(id));
        }
        else foreach (var window in group.Windows)
        {
            var title = window.Title.Length <= 64 ? window.Title : window.Title[..63] + "…";
            if (chooserOnly)
                AddItem(menu.Items, title, window, (manager, id) => manager.FocusWindow(id));
            else
            {
                var submenu = new MenuFlyoutSubItem { Text = title };
                AddItem(submenu.Items, "Показать окно", window, (manager, id) => manager.FocusWindow(id));
                AddItem(submenu.Items, "Свернуть окно", window, (manager, id) => manager.MinimizeWindow(id));
                AddItem(submenu.Items, "Закрыть окно", window, (manager, id) => manager.CloseWindow(id));
                menu.Items.Add(submenu);
            }
        }
        if (!chooserOnly && group.App is { } app)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
            var launch = new MenuFlyoutItem { Text = "Открыть приложение" };
            launch.Click += async (_, _) => await LaunchStripAppAsync(app.Id);
            menu.Items.Add(launch);
        }
        if (menu.Items.Count == 0) return;

        EnableInput();
        _runningAppMenu = menu;
        HoldRevealed();
        menu.Opened += (_, _) => ThemeApplicator.ApplyTransientTheme(Root);
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_runningAppMenu, menu)) return;
            _runningAppMenu = null;
            RestoreInput();
        };
        menu.ShowAt(anchor);

        void AddItem(IList<MenuFlyoutItemBase> items, string title, WindowInfo window, Func<IWindowManager, string, bool> action)
        {
            var item = new MenuFlyoutItem { Text = title };
            item.Click += (_, _) =>
            {
                if (_stripWindowManager is { } manager && ValidatedStripWindow(window) is { } current)
                    _ = action(manager, current.Id);
            };
            items.Add(item);
        }
    }
}
