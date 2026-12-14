using System.Diagnostics;
using GlazeShell.App.Presentation;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Interfaces;
using GlazeShell.Core.Models;
using GlazeShell.Core.Theming;
using GlazeShell.Windows.Applications;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.UI;
using ShellApp = GlazeShell.Core.Models.Application;

namespace GlazeShell.App;

internal sealed partial class DockGroupShelf : Window
{
    private const double LipHeight = 37;
    private readonly ThemeApplicator _themes;
    private readonly IApplicationManager _catalog;
    private readonly IApplicationLauncher _launcher;
    private readonly Grid _root = new();
    private readonly Button _handle = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(5, 4, 5, 3),
        Padding = new Thickness(5, 0, 5, 0), MinWidth = 0, MinHeight = 0,
    };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 };
    private Action<int>? _cycle;
    private bool _paging;
    private readonly StackPanel _body = new() { Spacing = 5, Padding = new Thickness(9, 3, 9, 10) };
    private readonly SolidColorBrush _background = new();
    private readonly UiFrameLoop _motion;
    private readonly SwitcherExcludedWindow? _exclusion;
    private readonly nint _hwnd;

    private DockAppGroup? _active;
    private DockGroupSlot _slot;
    private RectInt32 _lastFrame;
    private double _scale = 1;
    private int _height;
    private int _lip;
    private bool _shown;
    private bool _closed;
    private bool _targetOpen;
    private double _fraction;
    private double _animationFrom;
    private long _animationStart;
    private long _holdUntil;
    private Color _tint;
    private bool _busy;
    private bool _catalogPending;
    private Dictionary<string, ShellApp>? _apps;
    private CancellationTokenSource? _iconLoad;
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    internal DockGroupShelf(ThemeApplicator themes, IApplicationManager catalog, IApplicationLauncher launcher, DockGroupSide side)
    {
        _themes = themes;
        _catalog = catalog;
        _launcher = launcher;
        Title = side == DockGroupSide.Left ? "Glaze Shell — Группы слева" : "Glaze Shell — Группы справа";
        _root.Background = _background;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LipHeight) });
        _root.RowDefinitions.Add(new RowDefinition());
        _handle.Content = _label;
        _handle.Click += (_, _) =>
        {
            if (_paging) _cycle?.Invoke(1);
            else SetOpen(true);
        };
        _handle.RightTapped += (_, args) =>
        {
            if (!_paging) return;
            _cycle?.Invoke(-1);
            args.Handled = true;
        };
        _handle.PointerWheelChanged += (_, args) =>
        {
            if (_cycle is not { } cycle) return;
            var delta = args.GetCurrentPoint(_handle).Properties.MouseWheelDelta;
            if (delta == 0) return;
            cycle(delta < 0 ? 1 : -1);
            args.Handled = true;
        };
        var content = new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(content, 1);
        _root.Children.Add(_handle);
        _root.Children.Add(content);
        Content = _root;

        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = presenter.IsMaximizable = presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd, useRedirectionBitmap: true);
        OverlayWindow.SetNonActivating(_hwnd, true);
        _exclusion = SwitcherExcludedWindow.TryAttach(_hwnd);
        _motion = new UiFrameLoop(DispatcherQueue, UpdateMotion);
        Closed += (_, _) =>
        {
            _closed = true;
            _motion.Stop();
            _iconLoad?.Cancel();
            CancelFolderLoad();
            _exclusion?.Dispose();
            (SystemBackdrop as PanelBackdrop)?.Dispose();
        };
    }

    internal void SetGroup(DockAppGroup group, Action<int>? cycle)
    {
        _cycle = cycle;
        if (ReferenceEquals(_active, group))
        {
            SetLabel(group.Name, GroupHelp());
            return;
        }
        _paging = false;
        _active = group;
        Title = "Glaze Shell — " + group.Name;
        SetLabel(group.Name, GroupHelp());
        if (_targetOpen) ShowGroupContent(group);

        string GroupHelp() => cycle is null ? group.Name : group.Name + " · колёсико: другие плашки";
    }

    internal void SetPager(int page, int pages, Action<int> cycle)
    {
        _paging = true;
        _cycle = cycle;
        Title = "Glaze Shell — Страницы плашек";
        SetLabel("›", $"Плашки: {page + 1}/{pages}. Нажми для следующей страницы; правый клик для предыдущей.");
    }

    private void SetLabel(string text, string accessible)
    {
        _label.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_handle, accessible);
        ToolTipService.SetToolTip(_handle, accessible);
    }

    internal void RefreshTheme()
    {
        if (_closed) return;
        var sample = _shown ? null : SampleUnderShelf();
        var light = sample?.Average.RelativeLuminance >= 0.179;
        _tint = _themes.ApplyDockContrast(_root, sample is null ? null : light, sample);
        if (!_themes.TransparencyEnabled || _themes.HighContrast) _background.Color = _tint;
        _ = _themes.ReconcilePanelBackdrop(this, PanelSurface.Dock, _tint,
            () => _ = DispatcherQueue.TryEnqueue(UpdateBackground));
        UpdateBackground();
    }

    private GlassBackdrop? SampleUnderShelf()
    {
        if (_slot.Width <= 0) return null;
        return ScreenLuminance.Sample(_slot.X, _slot.Bottom - _lip, _slot.Width, Math.Max(_lip, 1));
    }

    private void UpdateBackground()
    {
        if (_closed) return;
        _background.Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(_tint,
            SystemBackdrop is PanelBackdrop { HasGlass: true } ? _themes.DockGlassOpacity : byte.MaxValue);
    }

    internal bool Observe(DockGroupSlot slot, double scale, double maxHeight, bool cursorAvailable, int x, int y, long now)
    {
        if (_closed) return false;
        if (maxHeight < 116)
        {
            Hide();
            return false;
        }
        var height = (int)Math.Round((_paging ? LipHeight : maxHeight) * scale);
        if (!_shown || slot != _slot || _height != height || _scale != scale)
        {
            var wasShown = _shown;
            _slot = slot;
            _scale = scale;
            _height = height;
            _lip = (int)Math.Round(LipHeight * scale);
            if (!wasShown) RefreshTheme();
            ApplyFrame();
            if (!wasShown)
            {
                OverlayWindow.ShowWithoutActivation(_hwnd);
                _shown = true;
            }
        }

        var over = cursorAvailable && _slot.Contains(x, y, _lastFrame.Height == 0 ? _lip :
            Math.Clamp(_slot.Bottom - _lastFrame.Y, _lip, _height)) &&
            OverlayWindow.WindowAtScreenPoint(x, y) == _hwnd;
        if (!_paging)
        {
            if (over) _holdUntil = now + 145;
            if (over || now >= _holdUntil) SetOpen(over || DragInProgress);
        }
        return over || _motion.IsRunning;
    }

    internal bool IsDragging => DragInProgress;

    internal void Hide()
    {
        if (!_shown || DragInProgress) return;
        _shown = false;
        _targetOpen = false;
        _fraction = 0;
        _holdUntil = 0;
        _motion.Stop();
        _iconLoad?.Cancel();
        CancelFolderLoad();
        OverlayWindow.HideWithoutActivation(_hwnd);
    }

    private void SetOpen(bool open)
    {
        if (_paging || _targetOpen == open) return;
        _targetOpen = open;
        _animationFrom = _fraction;
        _animationStart = Stopwatch.GetTimestamp();
        if (open && _active is { } group) ShowGroupContent(group);
        if (!open) CancelFolderLoad();
        if (_themes.ReduceMotion)
        {
            _motion.Stop();
            _fraction = open ? 1 : 0;
            ApplyFrame();
            return;
        }
        _motion.Start();
    }

    private void UpdateMotion()
    {
        var progress = UiFrameLoop.Progress(_animationStart, _targetOpen ? 220 : 175);
        _fraction = _animationFrom + ((_targetOpen ? 1.0 : 0.0) - _animationFrom) * UiFrameLoop.Ease(progress);
        ApplyFrame();
        if (progress >= 1) _motion.Stop();
    }

    private void ApplyFrame()
    {
        var visible = _lip + (int)Math.Round((_height - _lip) * _fraction);
        var bounds = new RectInt32(_slot.X, _slot.Bottom - visible, _slot.Width, _height);
        if (_lastFrame == bounds) return;
        var clip = new PixelRect(0, 0, _slot.Width, visible);
        var region = new PixelRegion(new PixelRect(0, 0, _slot.Width - 1, _height - 1), (int)Math.Round(13 * _scale));
        if (bounds.Width != _lastFrame.Width || bounds.Height != _lastFrame.Height)
        {
            AppWindow.MoveAndResize(bounds);
            OverlayWindow.ApplyRoundedRegion(_hwnd, region, true, clip);
        }
        else
        {
            if (bounds.Y < _lastFrame.Y)
            {
                AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
                OverlayWindow.ApplyRoundedRegion(_hwnd, region, true, clip);
            }
            else
            {
                OverlayWindow.ApplyRoundedRegion(_hwnd, region, true, clip);
                AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
            }
        }
        _lastFrame = bounds;
    }

    private void ShowGroupContent(DockAppGroup group)
    {
        CancelFolderLoad();
        _iconLoad?.Cancel();
        if (group.AppIds.Count == 0 && group.Folders.Count == 1)
        {
            _ = ShowFolderAsync(group.Folders[0], allowBack: false);
            return;
        }
        ShowItems(group);
    }

    private void ShowItems(DockAppGroup group)
    {
        _body.Children.Clear();
        var activeIcons = new List<(ShellApp App, Image Image)>();
        foreach (var path in group.Folders)
        {
            var folder = MakeRow(SettingsWindow.FolderLabel(path), "\uE8B7");
            folder.Click += (_, _) => _ = ShowFolderAsync(path, allowBack: true);
            var hovered = false;
            folder.PointerEntered += async (_, _) =>
            {
                hovered = true;
                await Task.Delay(230);
                if (!_closed && _targetOpen && hovered && folder.IsLoaded)
                    await ShowFolderAsync(path, allowBack: true);
            };
            folder.PointerExited += (_, _) => hovered = false;
            _body.Children.Add(folder);
        }
        if (_apps is null && group.AppIds.Count > 0)
        {
            AddStatus("Загружаю приложения…");
            if (!_catalogPending) _ = LoadCatalogAsync();
            return;
        }
        foreach (var id in group.AppIds)
        {
            if (_apps?.GetValueOrDefault(id) is not { } app)
            {
                var missing = MakeRow("Недоступное приложение", "\uECAA");
                missing.IsEnabled = false;
                _body.Children.Add(missing);
                continue;
            }
            var image = new Image { Width = 23, Height = 23, Stretch = Stretch.Uniform };
            var iconKey = IconKey(app.Id);
            if (_icons.GetValueOrDefault(iconKey) is { } cached) image.Source = cached;
            if (!_icons.ContainsKey(iconKey)) activeIcons.Add((app, image));
            var row = MakeRow(app.Name, "\uECAA", image);
            row.Click += async (_, _) => await LaunchAsync(app.Id);
            _body.Children.Add(row);
        }
        if (_body.Children.Count == 0) AddStatus("Добавь приложения или папки в настройках Dock.");
        _iconLoad?.Cancel();
        if (activeIcons.Count > 0)
        {
            var cancellation = new CancellationTokenSource();
            _iconLoad = cancellation;
            _ = LoadIconsAsync(activeIcons, cancellation);
        }
    }

    private async Task LoadCatalogAsync()
    {
        _catalogPending = true;
        try
        {
            var all = await _catalog.DiscoverAsync();
            if (_closed) return;
            _apps = all.DistinctBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase);
            if (_targetOpen && _active is { } group && _folderPath is null) ShowItems(group);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!_closed && _targetOpen) AddStatus("Не удалось прочитать список приложений.");
        }
        finally { _catalogPending = false; }
    }

    private int IconSize => Math.Clamp((int)Math.Ceiling(32 * _scale), 48, 128);
    private string IconKey(string id) => $"{IconSize}:{id}";

    private async Task LoadIconsAsync(List<(ShellApp App, Image Image)> rows, CancellationTokenSource cancellation)
    {
        var size = IconSize;
        try
        {
            foreach (var (app, image) in rows)
            {
                if (cancellation.IsCancellationRequested || _closed) return;
                var identity = new DockIconIdentity(app.ApplicationUserModelId, app.PackageFamilyName,
                    app.IconPath, app.IconIndex ?? 0, app.ExecutablePath, null);
                var pixels = await Task.Run(() => DockIconResolver.TryResolveAsync(identity, null, size), cancellation.Token);
                if (cancellation.IsCancellationRequested || _closed) return;
                var icon = pixels is null ? null : IconBitmap.Create(pixels, size);
                image.Source = icon;
                if (_icons.Count >= 192) _icons.Clear();
                _icons[$"{size}:{app.Id}"] = icon;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        { Debug.WriteLine("GlazeShell: could not load a Dock group icon."); }
        finally
        {
            if (ReferenceEquals(_iconLoad, cancellation)) _iconLoad = null;
            cancellation.Dispose();
        }
    }

    private async Task LaunchAsync(string id)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if (!(await _launcher.LaunchAsync(id)).Started && !_closed) AddStatus("Не удалось запустить приложение.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            if (!_closed) AddStatus("Не удалось запустить приложение.");
        }
        finally { _busy = false; }
    }

    private static Button MakeRow(string label, string glyph, Image? image = null)
    {
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        var fallback = new FontIcon { Glyph = glyph, FontSize = 14 };
        content.Children.Add(fallback);
        if (image is not null)
        {
            if (image.Source is not null) fallback.Visibility = Visibility.Collapsed;
            image.ImageOpened += (_, _) => fallback.Visibility = Visibility.Collapsed;
            content.Children.Add(image);
        }
        var text = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        var row = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(7, 4, 7, 4), MinHeight = 33 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, label);
        ToolTipService.SetToolTip(row, label);
        return row;
    }

    private void AddStatus(string message) => _body.Children.Add(new TextBlock
    { Text = message, Margin = new Thickness(5, 4, 5, 4), TextWrapping = TextWrapping.Wrap });
}
