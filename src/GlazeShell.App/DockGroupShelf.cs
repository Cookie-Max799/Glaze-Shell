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
    internal const double StripHeight = 9;
    internal const double PagerHeight = 24;
    internal const double LipHeight = 35;
    private const double ApproachHeight = 25;
    private const int OpenDelayMs = 260;
    private readonly ThemeApplicator _themes;
    private readonly IApplicationManager _catalog;
    private readonly IApplicationLauncher _launcher;
    private readonly Func<(bool? Light, GlassBackdrop? Sample)>? _dockPalette;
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
    private readonly SolidColorBrush _stripOutline = new();
    private readonly Border _strip = new()
    {
        Height = StripHeight, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
        BorderThickness = new Thickness(0, 1, 0, 0), IsHitTestVisible = false,
    };
    private readonly ScrollViewer _content = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly StackPanel _body = new() { Spacing = 5, Padding = new Thickness(9, 3, 9, 10) };
    private readonly SolidColorBrush _background = new();
    private readonly UiFrameLoop _motion;
    internal DockGroupEdgeReveal EdgeReveal { get; } = new();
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
    private bool _targetTitle;
    private double _visibleDip = StripHeight;
    private double _animationFrom;
    private long _animationStart;
    private long _holdUntil;
    private long _directSince;
    private (int X, int Y)? _approachedAt;
    private Color _tint;
    private bool _busy;
    private bool _catalogPending;
    private Dictionary<string, ShellApp>? _apps;
    private CancellationTokenSource? _iconLoad;
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    internal DockGroupShelf(ThemeApplicator themes, IApplicationManager catalog, IApplicationLauncher launcher, DockGroupSide side,
        Func<(bool? Light, GlassBackdrop? Sample)>? dockPalette = null)
    {
        IsLeftSide = side == DockGroupSide.Left;
        _themes = themes;
        _catalog = catalog;
        _launcher = launcher;
        _dockPalette = dockPalette;
        Title = side == DockGroupSide.Left ? "Glaze Shell — Группы слева" : "Glaze Shell — Группы справа";
        _root.Background = _background;
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LipHeight) });
        _root.RowDefinitions.Add(new RowDefinition());
        _handle.Content = _label;
        _handle.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _handle.BorderThickness = new Thickness(0);
        _handle.Resources["ButtonBackground"] = _handle.Background;
        _handle.Resources["ButtonBackgroundPointerOver"] = _handle.Background;
        _handle.Resources["ButtonBackgroundPressed"] = _handle.Background;
        _strip.CornerRadius = new CornerRadius(4, 4, 1, 1);
        // ApplyDockContrast updates existing local resources, not the shared app brushes.
        _root.Resources["GlazeDockTipText"] = new SolidColorBrush(Microsoft.UI.Colors.White);
        _handle.Click += (_, _) =>
        {
            if (_paging) _cycle?.Invoke(1);
            else
            {
                _holdUntil = Environment.TickCount64 + 480;
                SetReveal(title: true, open: true);
            }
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
        _content.Content = _body;
        Grid.SetRow(_content, 1);
        // The collapsed body is the same continuous backdrop as the expanded shelf.
        // Only the top edge needs its own brush to separate it from the desktop.
        _strip.BorderBrush = _stripOutline;
        _root.Children.Add(_content);
        _root.Children.Add(_handle);
        _root.Children.Add(_strip);
        Content = _root;
        InitializeGroupDrop();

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
        _visibleDip = PagerHeight;
        _handle.Margin = new Thickness(0);
        _root.RowDefinitions[0].Height = new GridLength(PagerHeight);
        _cycle = cycle;
        Title = "Glaze Shell — Страницы плашек";
        SetLabel("›", $"Плашки: {page + 1}/{pages}. Нажми для следующей страницы; правый клик для предыдущей.");
    }

    private void SetLabel(string text, string accessible)
    {
        _label.Text = text;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_handle, accessible);
        ToolTipService.SetToolTip(_handle, _paging ? accessible : null);
    }

    internal void RefreshTheme()
    {
        if (_closed) return;
        var palette = _dockPalette?.Invoke() ?? default;
        _tint = _themes.ApplyDockContrast(_root, _themes.TransparencyEnabled ? palette.Light : null, palette.Sample);
        if (_root.Resources.TryGetValue("GlazeDockTipText", out var text) && text is SolidColorBrush labelInk)
        {
            _label.Foreground = labelInk;
            _handle.Foreground = labelInk;
            _stripOutline.Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(labelInk.Color,
                DockContrast.ShelfEdgeOpacity(_themes.DockGlassOpacity, _themes.HighContrast));
        }
        if (!_themes.TransparencyEnabled || _themes.HighContrast) _background.Color = _tint;
        _ = _themes.ReconcilePanelBackdrop(this, PanelSurface.Dock, _tint,
            () => _ = DispatcherQueue.TryEnqueue(UpdateBackground), bindClientBrushFirst: true);
        UpdateBackground();
    }

    private void UpdateBackground()
    {
        if (_closed) return;
        _background.Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(_tint,
            SystemBackdrop is PanelBackdrop { HasGlass: true } ? _themes.DockGlassOpacity : byte.MaxValue);
    }

    internal bool Observe(DockGroupSlot slot, double scale, double maxHeight, bool cursorAvailable, int x, int y, long now,
        bool allowOccludedPointer = false, bool allowTitle = true)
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
            _lip = Math.Max(2, (int)Math.Round((_paging ? PagerHeight : StripHeight) * scale));
            if (_targetOpen && !_motion.IsRunning) _visibleDip = TargetHeight;
            if (!wasShown || !_targetTitle) RefreshTheme();
            ApplyFrame();
            if (!wasShown)
            {
                OverlayWindow.ShowWithoutActivation(_hwnd);
                OverlayWindow.RaiseTopMost(_hwnd);
                _shown = true;
            }
        }

        var over = cursorAvailable && _slot.Contains(x, y, _lastFrame.Height == 0 ? _lip :
            Math.Clamp(_slot.Bottom - _lastFrame.Y, _lip, _height)) &&
            (allowOccludedPointer || OverlayWindow.WindowAtScreenPoint(x, y) == _hwnd ||
             !PanelOcclusion.IntersectsWindow(new PixelRect(x, y, 1, 1)));
        if (_paging || !allowTitle) return over;

        // Rising under a stationary pointer must not turn a preview into a full open.
        // Reaching the strip or moving onto the emerging title is the stronger gesture.
        var near = cursorAvailable && !over &&
            _slot.Contains(x, y, (int)Math.Round(ApproachHeight * scale)) &&
            (allowOccludedPointer || !PanelOcclusion.IntersectsWindow(new PixelRect(x, y, 1, 1)));
        if (near && !_targetTitle) _approachedAt = (x, y);
        if (!near && !over) _approachedAt = null;
        var onStrip = _slot.Contains(x, y, _lip);
        var direct = over && (DesktopFileDrag.IsActive || _targetOpen || onStrip || _approachedAt is not { } origin ||
            Math.Abs(origin.X - x) + Math.Abs(origin.Y - y) >= 4 * scale);
        if (over) _holdUntil = now + 145;
        if (direct)
        {
            if (_directSince == 0) _directSince = now;
        }
        else
        {
            _directSince = 0;
        }
        var open = (direct && now - _directSince >= (DesktopFileDrag.IsActive ? 125 : OpenDelayMs)) ||
            (_targetOpen && now < _holdUntil) || DragInProgress;
        SetReveal(title: near || over || open || (_targetTitle && now < _holdUntil), open);

        return near || over || _motion.IsRunning;
    }

    internal bool IsLeftSide { get; }
    internal bool IsDragging => DragInProgress;
    internal bool HitsPoint(int x, int y, bool includePager = false) => _shown && (includePager || !_paging) &&
        _slot.Contains(x, y, Math.Clamp(_slot.Bottom - _lastFrame.Y, _lip, _height));

    internal void Hide()
    {
        _ = EdgeReveal.Observe(false, false, false, 0);
        if (!_shown || DragInProgress) return;
        _shown = false;
        _targetOpen = false;
        _targetTitle = false;
        _visibleDip = _paging ? PagerHeight : StripHeight;
        _holdUntil = 0;
        _directSince = 0;
        _approachedAt = null;
        _motion.Stop();
        _iconLoad?.Cancel();
        CancelFolderLoad();
        OverlayWindow.HideWithoutActivation(_hwnd);
    }

    private double TargetHeight => _targetOpen ? _height / _scale : _targetTitle ? LipHeight : StripHeight;

    private void SetReveal(bool title, bool open)
    {
        if (_paging || (_targetTitle == title && _targetOpen == open)) return;
        var wasOpen = _targetOpen;
        _targetTitle = title;
        _targetOpen = open;
        _animationFrom = _visibleDip;
        _animationStart = Stopwatch.GetTimestamp();
        if (open && !wasOpen && _active is { } group) ShowGroupContent(group);
        if (!open && wasOpen)
        {
            CancelFolderLoad();
            _iconLoad?.Cancel();
        }
        if (_themes.ReduceMotion)
        {
            _motion.Stop();
            _visibleDip = TargetHeight;
            ApplyFrame();
            return;
        }
        _motion.Start();
    }

    private void UpdateMotion()
    {
        var target = TargetHeight;
        var duration = _targetOpen ? 215 : _animationFrom > LipHeight ? 185 : 135;
        var progress = UiFrameLoop.Progress(_animationStart, duration);
        _visibleDip = _animationFrom + (target - _animationFrom) * UiFrameLoop.Ease(progress);
        ApplyFrame();
        if (progress >= 1) _motion.Stop();
    }

    private void ApplyFrame()
    {
        var titleOpacity = _paging ? 1 : Math.Clamp((_visibleDip - StripHeight - 4) / (LipHeight - StripHeight - 4), 0, 1);
        _handle.Opacity = titleOpacity;
        _handle.IsHitTestVisible = titleOpacity >= 0.65;
        _strip.Opacity = _paging ? 0 : 1 - titleOpacity;
        _content.IsHitTestVisible = _targetOpen;
        var visible = Math.Clamp((int)Math.Round(_visibleDip * _scale), _lip, _height);
        var bounds = new RectInt32(_slot.X, _slot.Bottom - visible, _slot.Width, _height);
        if (_lastFrame == bounds) return;
        var clip = new PixelRect(0, 0, _slot.Width, visible);
        var radius = visible <= _lip ? 0 : (int)Math.Round(13 * _scale);
        if (bounds.Width != _lastFrame.Width || bounds.Height != _lastFrame.Height)
        {
            AppWindow.MoveAndResize(bounds);
            OverlayWindow.ApplyTopRoundedRegion(_hwnd, clip, radius);
        }
        else
        {
            if (bounds.Y < _lastFrame.Y)
            {
                AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
                OverlayWindow.ApplyTopRoundedRegion(_hwnd, clip, radius);
            }
            else
            {
                OverlayWindow.ApplyTopRoundedRegion(_hwnd, clip, radius);
                AppWindow.Move(new PointInt32(bounds.X, bounds.Y));
            }
        }
        _lastFrame = bounds;
    }

    private void ShowGroupContent(DockAppGroup group)
    {
        CancelFolderLoad();
        _iconLoad?.Cancel();
        if (group.OpenFolderDirectly)
        {
            _ = ShowFolderAsync(DockFolderLocation.OpenRoot(group.Folders[0], returnsToGroup: false));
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
            folder.Click += (_, _) => _ = ShowFolderAsync(DockFolderLocation.OpenRoot(path, returnsToGroup: true));
            _body.Children.Add(folder);
        }
        if (_apps is null && group.AppIds.Any(id => DockAppGroup.LocalEntryPath(id) is null))
        {
            AddStatus("Загружаю приложения…");
            if (!_catalogPending) _ = LoadCatalogAsync();
            return;
        }
        foreach (var id in group.AppIds)
        {
            if (DockAppGroup.LocalEntryPath(id) is { } path)
            {
                var shortcut = MakeRow(DockAppGroup.LocalEntryLabel(path), "\uE8A7");
                shortcut.Click += (_, _) =>
                {
                    if (File.Exists(path)) ShellTargets.Open(path);
                    else AddStatus("Файл больше не находится по этому пути.");
                };
                _body.Children.Add(shortcut);
                continue;
            }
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
        if (_body.Children.Count == 0) AddStatus("Перетащи сюда приложение, файл или папку либо добавь их в настройках этой плашки.");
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
            if (_targetOpen && _active is { } group && _folderLocation is null) ShowItems(group);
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
