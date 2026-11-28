using GlazeShell.App.Presentation;
using GlazeShell.Windows.Applications;
using GlazeShell.Data.Persistence;
using GlazeShell.Infrastructure.Logging;
using GlazeShell.App.Theming;
using GlazeShell.Core.Models;
using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.SystemStatus;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace GlazeShell.App;

internal sealed class AppSwitcherWindow : Window
{
    private const double Gap = 18;
    private const double TitleHeight = 30;
    private const double DesktopStripHeight = 172;
    private const double DesktopTopPadding = 44;
    private const double ResizeGripSize = 28;
    private const double StatusHeight = 26;
    private const int MaxColumns = 4;

    private readonly ThemeApplicator _themes;
    private readonly Image _wallpaper = new() { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
    private string? _wallpaperPath;
    private readonly Canvas _cards = new();
    private readonly StackPanel _desktops = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        Spacing = Gap,
    };
    private readonly Grid _desktopStrip = new();
    private readonly ScrollViewer _desktopScroll;
    private readonly Func<RectInt32?> _getDockBounds;
    private readonly JsonUserDataStore _store;
    private readonly FileLogger _logger;
    private bool _placementsDirty;
    private readonly TextBlock _status = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
    private readonly Dictionary<(string Monitor, long Window, int ProcessId), Rect> _customBounds = [];
    private readonly Dictionary<string, BitmapImage> _desktopWallpapers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<IconPixels?>> _desktopIconRequests = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PreviewTile> _tiles = [];
    private readonly DispatcherQueueTimer _pointerTimer;
    private readonly nint _hwnd;
    private IReadOnlyList<SwitchableWindow> _windows = [];
    private string _monitorId = string.Empty;
    private RectInt32 _screen;
    private double _width;
    private double _height;
    private double _scale = 1;
    private int _perPage = 1;
    private int _page = -1;
    private bool _leftDown;
    private readonly List<(Button Button, Action Invoke)> _desktopActions = [];
    private Button? _desktopActionPressed;
    private Button? _lastDesktopAction;
    private long _lastDesktopActionAt;
    private PreviewTile? _pressed;
    private Point _pressPoint;
    private Rect _pressBounds;
    private bool _dragging;
    private bool _resizing;
    private int _tileZIndex;
    private int _selectedIndex = -1;
    private long _appearAt;
    private long _pageAt;
    private double _previewOpacity = 1;
    private bool _presenting;
    private bool _selectionAnimating;
    private TaskCompletionSource<bool>? _desktopConfirmation;
    private bool _editingDesktop;

    public AppSwitcherWindow(
        ThemeApplicator themes, Func<RectInt32?> getDockBounds, JsonUserDataStore store, FileLogger logger)
    {
        _themes = themes;
        _getDockBounds = getDockBounds;
        _store = store;
        _logger = logger;
        foreach (var placement in _store.LoadOverviewPlacements())
        {
            _customBounds[(placement.MonitorId, placement.WindowHandle, placement.ProcessId)] =
                new Rect(placement.X, placement.Y, placement.Width, placement.Height);
        }
        _desktopStrip.Children.Add(_desktops);
        var root = new Grid { Background = Brush("GlazeTopBarGlassBrush") };
        Grid.SetRowSpan(_wallpaper, 2);
        root.Children.Add(_wallpaper);
        var shade = new Border
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(82, 10, 12, 23)),
            IsHitTestVisible = false,
        };
        Grid.SetRowSpan(shade, 2);
        root.Children.Add(shade);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DesktopStripHeight) });
        root.RowDefinitions.Add(new RowDefinition());

        _desktopScroll = new ScrollViewer
        {
            Content = _desktopStrip,
            Background = Brush("GlazeTopBarGlassBrush"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(Gap, DesktopTopPadding, Gap, 0),
        };
        root.Children.Add(_desktopScroll);
        Grid.SetRow(_cards, 1);
        root.Children.Add(_cards);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        _status.VerticalAlignment = VerticalAlignment.Bottom;
        _status.IsHitTestVisible = false;
        _status.Margin = new Thickness(Gap, 0, Gap, 4);
        root.Children.Add(_status);
        themes.ApplyFromSettings(root, root);
        SystemBackdrop = themes.CreatePanelBackdrop(PanelSurface.TopBar);
        Content = root;
        Title = "Glaze Shell — Обзор окон";
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_hwnd);
        OverlayWindow.SetNonActivating(_hwnd, true);
        OverlayWindow.UseRoundedCorners(_hwnd);
        _pointerTimer = DispatcherQueue.CreateTimer();
        _pointerTimer.Interval = TimeSpan.FromMilliseconds(16);
        _pointerTimer.Tick += OnPointerTick;
        Closed += (_, _) =>
        {
            _pointerTimer.Stop();
            _pointerTimer.Tick -= OnPointerTick;
            ClearThumbnails();
            (SystemBackdrop as IDisposable)?.Dispose();
        };
    }

    public event Action<int>? ItemActivated;

    public event Action<VirtualDesktopSlot, bool>? EditDesktopRequested;

    public event Action? DesktopSwitched;

    public int Columns { get; private set; } = 1;

    public void ShowOverview(IReadOnlyList<SwitchableWindow> windows, int selectedIndex, MonitorInfo monitor)
    {
        var bounds = monitor.Bounds;
        _scale = monitor.ScaleFactor;
        _monitorId = monitor.Id;
        _screen = new RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        AppWindow.MoveAndResize(_screen);
        _width = bounds.Width / _scale;
        _height = bounds.Height / _scale;
        _desktopStrip.MinWidth = Math.Max(0, _width - 2 * Gap);
        UpdateWallpaper();
        var desktops = VirtualDesktopStrip.Read();
        if (desktops.FirstOrDefault(desktop => desktop.IsCurrent)?.Id is { } currentDesktop)
        {
            VirtualDesktopStrip.PlaceOverviewOnDesktop(_hwnd, currentDesktop);
        }

        _pageAt = 0;
        _previewOpacity = _themes.ReduceMotion ? 1 : 0;
        ((UIElement)Content).Opacity = _previewOpacity;
        PopulateDesktops(desktops, windows);
        Refresh(windows, selectedIndex);
        _appearAt = _themes.ReduceMotion ? 0 : Environment.TickCount64;
        OverlayWindow.ShowWithoutActivation(_hwnd);
        OverlayWindow.RaiseTopMost(_hwnd);
        _desktopActionPressed = null;
        _leftDown = OverlayWindow.IsLeftButtonDown();
        _presenting = true;
        _pointerTimer.Start();
    }

    public void Refresh(IReadOnlyList<SwitchableWindow> windows, int selectedIndex)
    {
        _windows = windows;
        _page = -1;
        var usableHeight = AutomaticHeight;
        var fittedColumns = (int)Math.Round(Math.Sqrt(windows.Count * _width / (1.6 * usableHeight)));
        Columns = Math.Clamp(fittedColumns, 1, Math.Min(MaxColumns, Math.Max(1, (int)(_width / 245))));
        var rows = Math.Clamp((int)(usableHeight / 150), 1, 3);
        _perPage = Columns * rows;
        SetSelection(selectedIndex);
    }

    public void ResetLayout(int selectedIndex)
    {
        _customBounds.Clear();
        _placementsDirty = true;
        SavePlacements();
        if (_page >= 0 && _windows.Count > 0)
        {
            _page = -1;
            SetSelection(selectedIndex);
        }
    }

    public void SetSelection(int selectedIndex)
    {
        _selectedIndex = selectedIndex;
        _selectionAnimating = true;
        var page = Math.Max(0, selectedIndex) / _perPage;
        if (_page != page)
        {
            _page = page;
            var animatePage = _presenting && !_themes.ReduceMotion;
            if (animatePage)
            {
                _cards.Opacity = 0;
                _previewOpacity = 0;
            }

            BuildPage();
            if (animatePage)
            {
                _pageAt = Environment.TickCount64;
            }
        }

        if (!_presenting || _themes.ReduceMotion)
        {
            UpdateSelection(snap: true);
        }
    }

    private void UpdateAnimation()
    {
        if (_appearAt != 0 || _pageAt != 0)
        {
            var now = Environment.TickCount64;
            var appearance = _themes.ReduceMotion ? 1 : Progress(_appearAt, now, 175);
            var page = _themes.ReduceMotion ? 1 : Progress(_pageAt, now, 125);
            ((UIElement)Content).Opacity = appearance;
            _cards.Opacity = page;
            _previewOpacity = appearance * page;
            foreach (var tile in _tiles)
            {
                UpdateThumbnail(tile);
            }

            _appearAt = appearance == 1 ? 0 : _appearAt;
            _pageAt = page == 1 ? 0 : _pageAt;
        }

        if (_selectionAnimating)
        {
            UpdateSelection(_themes.ReduceMotion);
        }
    }

    private void UpdateSelection(bool snap)
    {
        _selectionAnimating = false;
        var normal = ((SolidColorBrush)Brush("GlazeBorderBrush")).Color;
        var selected = ((SolidColorBrush)Brush("GlazeAccentBrush")).Color;
        foreach (var tile in _tiles)
        {
            var target = tile.Index == _selectedIndex ? 1.0 : 0.0;
            var value = snap ? target : tile.Selection + (target - tile.Selection) * 0.28;
            if (Math.Abs(value - target) < 0.01)
            {
                value = target;
            }

            _selectionAnimating |= value != target;
            if (tile.Selection != value || snap)
            {
                tile.Selection = value;
                tile.Outline.Color = GlazePalette.WithAlpha(
                    GlazePalette.Mix(normal, selected, value),
                    (byte)Math.Round(normal.A + (selected.A - normal.A) * value));
                tile.Border.BorderThickness = new Thickness(2 + value);
            }
        }
    }

    private static double Progress(long start, long now, int duration)
    {
        if (start == 0)
        {
            return 1;
        }

        var elapsed = Math.Clamp((now - start) / (double)duration, 0, 1);
        return 1 - Math.Pow(1 - elapsed, 3);
    }

    public void HideOverview()
    {
        _presenting = false;
        _desktopConfirmation?.TrySetResult(false);
        _cards.Opacity = 1;
        SavePlacements();
        _pointerTimer.Stop();
        AppWindow.Hide();
        ClearThumbnails();
        _cards.Children.Clear();
        _tiles.Clear();
        _windows = [];
    }

    private void UpdateWallpaper()
    {
        var path = _themes.HighContrast ? null : DesktopWallpaper.ReadWallpaperPath();
        if (string.Equals(path, _wallpaperPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _wallpaperPath = path;
        _wallpaper.Source = Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.IsFile
            ? new BitmapImage(uri) { DecodePixelWidth = 2560 }
            : null;
    }

    private void PopulateDesktops(IReadOnlyList<VirtualDesktopSlot> desktops, IReadOnlyList<SwitchableWindow> currentWindows)
    {
        var windowsByDesktop = VirtualDesktopStrip.ReadWindows();
        _desktopActions.Clear();
        _desktops.Children.Clear();
        foreach (var desktop in desktops)
        {
            var preview = new Grid { Background = Brush("GlazeGlassBrush") };
            if (GetDesktopWallpaper(desktop) is { } wallpaper)
            {
                preview.Children.Add(new Image { Source = wallpaper, Stretch = Stretch.UniformToFill });
            }

            var windows = desktop.IsCurrent
                ? currentWindows.Select(window => new DesktopWindowInfo(window.Title, window.ExecutablePath)).ToList()
                : desktop.Id is { } deskId ? windowsByDesktop.GetValueOrDefault(deskId) : null;
            if (windows is { Count: > 0 })
            {
                var icons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Spacing = 4,
                };
                foreach (var window in windows.Take(5))
                {
                    icons.Children.Add(CreateDesktopWindowIcon(window));
                }

                if (windows.Count > 5)
                {
                    icons.Children.Add(new TextBlock
                    {
                        Text = $"+{windows.Count - 5}",
                        Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center,
                        FontSize = 10,
                    });
                }

                preview.Children.Add(new Border
                {
                    Margin = new Thickness(4),
                    Padding = new Thickness(5, 3, 5, 3),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(7),
                    Background = Brush("GlazePanelCardBrush"),
                    Child = icons,
                });
            }
            else if (preview.Children.Count == 0)
            {
                preview.Children.Add(new FontIcon
                {
                    Glyph = "\uE7F4",
                    FontSize = 24,
                    Foreground = Brush("GlazeGlassTextMutedBrush"),
                });
            }
            var card = new StackPanel { Width = 160, Spacing = 5 };
            var thumbnail = new Border
            {
                Height = 86,
                BorderBrush = Brush(desktop.IsCurrent ? "GlazeAccentBrush" : "GlazeBorderBrush"),
                BorderThickness = new Thickness(desktop.IsCurrent ? 2 : 1),
                CornerRadius = new CornerRadius(8),
                Child = preview,
            };
            if (desktop.CanEdit && desktop.Id is { } id)
            {
                var open = new Button
                {
                    Width = 160,
                    Padding = new Thickness(0),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = thumbnail,
                };
                BindDesktopAction(open, "Перейти на " + desktop.Name, () =>
                {
                    if (desktop.IsCurrent || VirtualDesktopStrip.TrySwitch(id))
                    {
                        DesktopSwitched?.Invoke();
                    }
                    else
                    {
                        _status.Text = "Не удалось переключить рабочий стол.";
                    }
                });
                var actions = new Grid();
                actions.Children.Add(open);
                if (desktops.Count > 1)
                {
                    var remove = CreateDesktopAction(
                        "Удалить " + desktop.Name, () => EditDesktopRequested?.Invoke(desktop, true), "\uE711");
                    remove.Margin = new Thickness(0, 4, 4, 0);
                    remove.HorizontalAlignment = HorizontalAlignment.Right;
                    remove.VerticalAlignment = VerticalAlignment.Top;
                    remove.Background = Brush("GlazePanelCardBrush");
                    actions.Children.Add(remove);
                }

                card.Children.Add(actions);
            }
            else
            {
                card.Children.Add(thumbnail);
            }

            var name = new TextBlock
            {
                Text = desktop.Name,
                Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (desktop.CanEdit && desktop.Id is { } editableId)
            {
                var caption = new Grid { ColumnSpacing = 3 };
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                caption.ColumnDefinitions.Add(new ColumnDefinition());
                caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                caption.Children.Add(CreateDesktopAction("Добавить рабочий стол слева", () => InsertDesktop(editableId, false)));
                var rename = new Button
                {
                    Padding = new Thickness(3, 1, 3, 1),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = name,
                };
                BindDesktopAction(rename, "Переименовать " + desktop.Name, () => EditDesktopRequested?.Invoke(desktop, false));
                Grid.SetColumn(rename, 1);
                caption.Children.Add(rename);
                var addRight = CreateDesktopAction("Добавить рабочий стол справа", () => InsertDesktop(editableId, true));
                Grid.SetColumn(addRight, 2);
                caption.Children.Add(addRight);
                card.Children.Add(new Border
                {
                    Background = Brush("GlazePanelCardBrush"),
                    CornerRadius = new CornerRadius(12),
                    Child = caption,
                });
            }
            else
            {
                card.Children.Add(name);
            }
            _desktops.Children.Add(card);
        }
    }

    private ImageSource? GetDesktopWallpaper(VirtualDesktopSlot desktop)
    {
        if (_themes.HighContrast)
        {
            return null;
        }

        if (desktop.WallpaperPath is not { Length: > 0 } path ||
            !Uri.TryCreate(path, UriKind.Absolute, out var uri) || !uri.IsFile || !File.Exists(path))
        {
            return _wallpaper.Source;
        }

        if (!_desktopWallpapers.TryGetValue(path, out var image))
        {
            if (_desktopWallpapers.Count >= 32)
            {
                _desktopWallpapers.Clear();
            }

            image = new BitmapImage(uri) { DecodePixelWidth = 360 };
            _desktopWallpapers.Add(path, image);
        }

        return image;
    }

    private Grid CreateDesktopWindowIcon(DesktopWindowInfo window)
    {
        var glyph = new FontIcon
        {
            Glyph = "\uE737",
            FontSize = 14,
            Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
        };
        var content = new Grid { Width = 17, Height = 17 };
        content.Children.Add(glyph);
        ToolTipService.SetToolTip(content, window.Title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(content, window.Title);
        if (window.ExecutablePath is { Length: > 0 } path)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            content.Children.Add(image);
            if (!_desktopIconRequests.TryGetValue(path, out var request))
            {
                if (_desktopIconRequests.Count >= 128)
                {
                    _desktopIconRequests.Clear();
                }

                request = Task.Run(() => ShellIconProvider.TryGetIcon(path, 32));
                _desktopIconRequests.Add(path, request);
            }

            _ = ApplyDesktopIconAsync(request, image, glyph);
        }

        return content;
    }

    private async Task ApplyDesktopIconAsync(Task<IconPixels?> request, Image image, FontIcon glyph)
    {
        try
        {
            var pixels = await request.ConfigureAwait(false);
            if (pixels is not null)
            {
                _ = DispatcherQueue.TryEnqueue(() =>
                {
                    if (IconBitmap.Create(pixels) is { } icon)
                    {
                        image.Source = icon;
                        glyph.Visibility = Visibility.Collapsed;
                    }
                });
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Could not load a desktop window icon.");
        }
    }

    private Button CreateDesktopAction(string label, Action action, string glyph = "\uE710")
    {
        var button = new Button
        {
            Width = 25,
            Height = 24,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = new FontIcon
            {
                Glyph = glyph,
                FontSize = 11,
                Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
            },
        };
        BindDesktopAction(button, label, action);
        return button;
    }

    private void BindDesktopAction(Button button, string label, Action action)
    {
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => InvokeDesktopAction(button, action);
        _desktopActions.Add((button, action));
    }

    private void InvokeDesktopAction(Button button, Action action)
    {
        var now = Environment.TickCount64;
        if (button == _lastDesktopAction && now - _lastDesktopActionAt < 250)
        {
            return;
        }

        _lastDesktopAction = button;
        _lastDesktopActionAt = now;
        action();
    }

    private void InsertDesktop(Guid desktop, bool after)
    {
        var inserted = VirtualDesktopStrip.TryInsert(desktop, after);
        PopulateDesktops(VirtualDesktopStrip.Read(), _windows);
        if (!inserted)
        {
            _status.Text = "Не удалось добавить рабочий стол в выбранное место.";
        }
    }

    public async Task EditDesktopAsync(VirtualDesktopSlot desktop, bool remove)
    {
        _pointerTimer.Stop();
        ((UIElement)Content).Opacity = 1;
        _desktopScroll.IsEnabled = false;
        _editingDesktop = true;
        foreach (var tile in _tiles)
        {
            UpdateThumbnail(tile);
        }
        OverlayWindow.SetNonActivating(_hwnd, false);
        try
        {
            Activate();
            _ = OverlayWindow.ActivateForInput(_hwnd);
            if (remove)
            {
                await ConfirmRemoveDesktopAsync(desktop);
                return;
            }

            var input = new TextBox { Text = desktop.Name, MaxLength = 128, Header = "Новое имя" };
            var dialog = new ContentDialog
            {
                XamlRoot = ((FrameworkElement)Content).XamlRoot,
                Title = "Переименовать рабочий стол",
                PrimaryButtonText = "Сохранить",
                CloseButtonText = "Отмена",
                DefaultButton = ContentDialogButton.Primary,
                Content = input,
            };
            var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var fields = new StackPanel { Spacing = 8 };
            fields.Children.Add(input);
            fields.Children.Add(error);
            dialog.Content = fields;
            dialog.Opened += (_, _) =>
            {
                _ = input.Focus(FocusState.Programmatic);
                input.SelectAll();
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (desktop.Id is not { } id || !VirtualDesktopStrip.TryRename(id, input.Text))
                {
                    args.Cancel = true;
                    error.Text = string.IsNullOrWhiteSpace(input.Text)
                        ? "Введите имя рабочего стола."
                        : "Windows не удалось переименовать рабочий стол.";
                }
            };
            _ = await dialog.ShowAsync();
        }
        finally
        {
            _editingDesktop = false;
            _desktopScroll.IsEnabled = true;
            OverlayWindow.SetNonActivating(_hwnd, true);
        }
    }

    private async Task ConfirmRemoveDesktopAsync(VirtualDesktopSlot desktop)
    {
        var root = (Grid)Content;
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _desktopConfirmation = completion;
        var title = new TextBlock
        {
            Text = "Удалить рабочий стол?",
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
        };
        var message = new TextBlock
        {
            Text = $"«{desktop.Name}» будет закрыт. Открытые окна перейдут на соседний стол.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
        };
        var cancel = new Button { Content = "Отмена" };
        var confirm = new Button
        {
            Content = "Удалить стол",
            Background = Brush("AccentFillColorDefaultBrush"),
            Foreground = Brush("TextOnAccentFillColorPrimaryBrush"),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(title);
        fields.Children.Add(message);
        var windows = desktop.IsCurrent
            ? _windows.Select(window => new DesktopWindowInfo(window.Title, window.ExecutablePath, window.Handle)).ToList()
            : desktop.Id is { } deskId ? VirtualDesktopStrip.ReadWindows().GetValueOrDefault(deskId) : null;
        var previewTiles = new List<(Border Surface, long Handle)>();
        if (windows is { Count: > 0 })
        {
            var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var window in windows.Take(3))
            {
                var surface = new Border
                {
                    Width = 110,
                    Height = 58,
                    CornerRadius = new CornerRadius(7),
                    Background = Brush("GlazeSurfaceBrush"),
                    Child = CreateDesktopWindowIcon(window),
                };
                var card = new StackPanel { Width = 110, Spacing = 3 };
                card.Children.Add(surface);
                card.Children.Add(new TextBlock
                {
                    Text = window.Title,
                    FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Brush("GlazePanelCardTextSecondaryBrush"),
                });
                previewRow.Children.Add(card);
                previewTiles.Add((surface, window.WindowHandle));
            }

            fields.Children.Add(new ScrollViewer
            {
                Content = previewRow,
                HorizontalScrollMode = ScrollMode.Enabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }
        fields.Children.Add(buttons);


        var sheet = new Border
        {
            Width = Math.Min(440, _width - 2 * Gap),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(Gap),
            Padding = new Thickness(18),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            BorderBrush = Brush("GlazeBorderBrush"),
            Background = Brush("GlazePanelCardBrush"),
            Child = fields,
        };
        var overlay = new Grid
        {
            Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(72, 18, 18, 22)),
        };
        overlay.Children.Add(sheet);
        Grid.SetRowSpan(overlay, 2);
        root.Children.Add(overlay);

        cancel.Click += (_, _) => completion.TrySetResult(false);
        confirm.Click += (_, _) =>
        {
            if (desktop.Id is { } id && VirtualDesktopStrip.TryRemove(id))
            {
                completion.TrySetResult(true);
            }
            else
            {
                message.Text = "Не удалось удалить этот стол. Возможно, он остался последним.";
            }
        };
        overlay.KeyDown += (_, args) =>
        {
            if (args.Key == global::Windows.System.VirtualKey.Escape)
            {
                args.Handled = true;
                completion.TrySetResult(false);
            }
        };
        var thumbnails = new List<DesktopThumbnail>();
        overlay.Loaded += (_, _) =>
        {
            _ = cancel.Focus(FocusState.Programmatic);
            if (desktop.IsCurrent)
            {
                foreach (var (surface, window) in previewTiles)
                {
                    var bounds = surface.TransformToVisual(root).TransformBounds(
                        new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
                    if (DesktopThumbnail.TryCreate(_hwnd, (nint)window, Pixels(bounds.X), Pixels(bounds.Y),
                        Pixels(bounds.Width), Pixels(bounds.Height)) is { } thumbnail)
                    {
                        thumbnails.Add(thumbnail);
                    }
                }
            }
        };

        try
        {
            _ = await completion.Task;
        }
        finally
        {
            foreach (var thumbnail in thumbnails)
            {
                thumbnail.Dispose();
            }

            root.Children.Remove(overlay);
            _desktopConfirmation = null;
        }
    }

    private (Button? Button, Action? Invoke) FindDesktopAction(double x, double y)
    {
        if (x < Gap || x >= _width - Gap || y < Gap || y >= DesktopStripHeight)
        {
            return default;
        }

        var point = new Point(x, y);
        for (var i = _desktopActions.Count - 1; i >= 0; i--)
        {
            var (button, action) = _desktopActions[i];
            var bounds = button.TransformToVisual((UIElement)Content)
                .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
            if (bounds.Contains(point))
            {
                return (button, action);
            }
        }

        return default;
    }

    private void BuildPage()
    {
        ClearThumbnails();
        _cards.Children.Clear();
        _tiles.Clear();
        _pressed = null;
        _tileZIndex = 0;
        var first = _page * _perPage;
        var count = Math.Min(_perPage, _windows.Count - first);
        _status.Text = count == 0 ? "Нет открытых окон" :
            _windows.Count > _perPage ? $"Страница {_page + 1} из {(_windows.Count + _perPage - 1) / _perPage}" : "";
        if (count <= 0)
        {
            return;
        }

        var rows = (count + Columns - 1) / Columns;
        var widths = new double[count];
        var heights = new double[count];
        var rowWidths = new double[rows];
        var rowHeights = new double[rows];

        for (var i = 0; i < count; i++)
        {
            var aspect = _windows[first + i].PreviewAspectRatio;
            var weight = 1.0 / (1 + (first + i) * 0.22);
            widths[i] = Math.Sqrt(weight * aspect);
            heights[i] = Math.Sqrt(weight / aspect);
            var row = i / Columns;
            rowWidths[row] += widths[i];
            rowHeights[row] = Math.Max(rowHeights[row], heights[i]);
        }

        var availableHeight = AutomaticHeight;

        var scale = Math.Max(1, (availableHeight - (rows + 1) * Gap - rows * TitleHeight) / rowHeights.Sum());
        for (var row = 0; row < rows; row++)
        {
            var columns = Math.Min(Columns, count - row * Columns);
            scale = Math.Min(scale, Math.Max(1, _width - (columns + 1) * Gap) / rowWidths[row]);
        }

        var totalHeight = scale * rowHeights.Sum() + rows * TitleHeight + (rows - 1) * Gap;
        var top = Math.Max(0, (availableHeight - totalHeight) / 2);
        for (var row = 0; row < rows; row++)
        {
            var columns = Math.Min(Columns, count - row * Columns);
            var sideSpace = _width - scale * rowWidths[row] - (columns - 1) * Gap;
            var x = sideSpace / 2;
            for (var column = 0; column < columns; column++)
            {
                var i = row * Columns + column;
                var width = scale * widths[i];
                var height = scale * heights[i] + TitleHeight;
                AddCard(first + i, x, top, width, height);
                x += width + Gap;
            }

            top += scale * rowHeights[row] + TitleHeight + Gap;
        }
    }

    private void AddCard(int index, double x, double y, double width, double height)
    {
        var window = _windows[index];
        var label = new TextBlock
        {
            Text = window.IsMinimized ? $"{window.Title} · свёрнуто" : window.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = TitleHeight - 4,
            Foreground = Brush("GlazeGlassTextPrimaryBrush"),
        };
        var content = new Grid();
        content.Children.Add(label);
        var card = new Border
        {
            Width = width,
            Height = height,
            Background = Brush("GlazeGlassBrush"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Child = content,
        };
        var grip = new TextBlock
        {
            Text = "◢",
            FontSize = 14,
            Foreground = Brush("GlazePanelCardTextPrimaryBrush"),
            Width = ResizeGripSize,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 3, 3),
        };
        ToolTipService.SetToolTip(grip, "Изменить размер. Перетащите угол или нажмите + / −");
        content.Children.Add(grip);
        var automatic = new Rect(x, y, width, height);
        var bounds = _customBounds.TryGetValue((_monitorId, window.Handle, window.ProcessId), out var saved)
            ? ConstrainMove(saved, automatic)
            : automatic;
        var tile = new PreviewTile(index, window.Handle, card, bounds);
        tile.Outline.Color = ((SolidColorBrush)Brush("GlazeBorderBrush")).Color;
        card.BorderBrush = tile.Outline;
        _tiles.Add(tile);
        _cards.Children.Add(card);
        ApplyTileBounds(tile, bounds);
        tile.Thumbnail = CreateThumbnail(tile);
        if (tile.Thumbnail is null)
        {
            content.Children.Insert(0, new FontIcon
            {
                Glyph = "\uE737",
                FontSize = 30,
                Foreground = Brush("GlazeGlassTextMutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, TitleHeight),
            });
        }
    }

    private void OnPointerTick(DispatcherQueueTimer sender, object args)
    {
        UpdateAnimation();
        var down = OverlayWindow.IsLeftButtonDown();
        var wasDown = _leftDown;
        _leftDown = down;
        if (!OverlayWindow.TryGetCursorPosition(_hwnd, out var x, out var y))
        {
            if (!down)
            {
                _pressed = null;
            }

            return;
        }

        var clientX = x / _scale;
        var clientY = y / _scale;
        if (down != wasDown)
        {
            var (button, action) = FindDesktopAction(clientX, clientY);
            if (down)
            {
                _desktopActionPressed = button;
            }
            else if (_desktopActionPressed is { } pressedButton)
            {
                _desktopActionPressed = null;
                if (button == pressedButton && action is not null)
                {
                    InvokeDesktopAction(button, action);
                }

                return;
            }
        }
        var point = new Point(clientX, clientY - DesktopStripHeight);
        if (down && !wasDown)
        {
            _pressed = HitTile(point);
            _pressPoint = point;
            _dragging = false;
            if (_pressed is { } pressed)
            {
                _pressBounds = pressed.Bounds;
                _resizing = point.X >= _pressBounds.Right - ResizeGripSize && point.Y >= _pressBounds.Bottom - ResizeGripSize;
            }

            return;
        }

        if (_pressed is not { } tile)
        {
            return;
        }

        if (down)
        {
            var dx = point.X - _pressPoint.X;
            var dy = point.Y - _pressPoint.Y;
            if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < 6)
            {
                return;
            }

            if (!_dragging)
            {
                _dragging = true;
                tile.ZIndex = ++_tileZIndex;
                Canvas.SetZIndex(tile.Border, tile.ZIndex);
                if (tile.Thumbnail is not null)
                {
                    tile.Thumbnail.Dispose();
                    tile.Thumbnail = CreateThumbnail(tile);
                }
            }

            var bounds = _resizing
                ? ConstrainResize(new Rect(_pressBounds.X, _pressBounds.Y,
                    ClampDimension(_pressBounds.Width + dx, _width - _pressBounds.X, 110),
                    ClampDimension(_pressBounds.Height + dy, CanvasHeight - _pressBounds.Y, 75)), _pressBounds)
                : ConstrainMove(new Rect(_pressBounds.X + dx, _pressBounds.Y + dy,
                    _pressBounds.Width, _pressBounds.Height), tile.Bounds);
            ApplyTileBounds(tile, bounds);
            _customBounds[(_monitorId, tile.Handle, _windows[tile.Index].ProcessId)] = bounds;
            _placementsDirty = true;
            return;
        }

        _pressed = null;
        if (_dragging)
        {
            SavePlacements();
        }
        else if (wasDown && tile == HitTile(point))
        {
            ItemActivated?.Invoke(tile.Index);
        }
    }

    public PixelRect? GetSelectionBounds(int index)
    {
        var tile = _tiles.FirstOrDefault(candidate => candidate.Index == index);
        return tile is null ? null : new PixelRect(
            _screen.X + Pixels(tile.Bounds.X), _screen.Y + Pixels(DesktopStripHeight + tile.Bounds.Y),
            Pixels(tile.Bounds.Width), Pixels(tile.Bounds.Height));
    }

    public void ResizeSelection(int index, int direction)
    {
        var tile = _tiles.FirstOrDefault(candidate => candidate.Index == index);
        if (tile is null)
        {
            return;
        }

        var previous = tile.Bounds;
        var scale = direction > 0 ? 1.1 : 1 / 1.1;
        var bounds = ConstrainResize(new Rect(previous.X, previous.Y,
            ClampDimension(previous.Width * scale, _width - previous.X, 110),
            ClampDimension(previous.Height * scale, CanvasHeight - previous.Y, 75)), previous);
        ApplyTileBounds(tile, bounds);
        _customBounds[(_monitorId, tile.Handle, _windows[index].ProcessId)] = bounds;
        _placementsDirty = true;
    }

    private void SavePlacements()
    {
        if (!_placementsDirty)
        {
            return;
        }

        try
        {
            _store.SaveOverviewPlacements(_customBounds.Select(entry =>
                new OverviewPlacement(entry.Key.Monitor, entry.Key.Window, entry.Key.ProcessId,
                    entry.Value.X, entry.Value.Y, entry.Value.Width, entry.Value.Height)));
            _placementsDirty = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PersistenceException)
        {
            _logger.Write(GlazeLogLevel.Warning, "AltTab", "Could not save overview placements.");
        }
    }

    private PreviewTile? HitTile(Point point)
    {
        PreviewTile? hit = null;
        foreach (var tile in _tiles)
        {
            if (tile.Bounds.Contains(point) && (hit is null || tile.ZIndex >= hit.ZIndex))
            {
                hit = tile;
            }
        }

        return hit;
    }

    private double CanvasHeight => Math.Max(1, _height - DesktopStripHeight);

    private double AutomaticHeight => Math.Max(1, (DockObstacle()?.Top ?? CanvasHeight) - StatusHeight);

    private Rect? DockObstacle()
    {
        if (_getDockBounds() is not { } dock)
        {
            return null;
        }

        var left = Math.Max(0, (dock.X - _screen.X) / _scale);
        var top = Math.Max(0, (dock.Y - _screen.Y) / _scale - DesktopStripHeight);
        var right = Math.Min(_width, (dock.X + dock.Width - _screen.X) / _scale);
        var bottom = Math.Min(CanvasHeight, (dock.Y + dock.Height - _screen.Y) / _scale - DesktopStripHeight);
        return right > left && bottom > top ? new Rect(left, top, right - left, bottom - top) : null;
    }

    private Rect ConstrainMove(Rect desired, Rect fallback)
    {
        var width = Math.Min(desired.Width, _width);
        var height = Math.Min(desired.Height, CanvasHeight);
        var x = Math.Clamp(desired.X, 0, _width - width);
        var y = Math.Clamp(desired.Y, 0, CanvasHeight - height);
        var candidate = new Rect(x, y, width, height);
        if (DockObstacle() is not { } dock || !Overlaps(candidate, dock))
        {
            return candidate;
        }

        Rect[] aroundDock =
        [
            new(dock.Left - width, y, width, height),
            new(dock.Right, y, width, height),
            new(x, dock.Top - height, width, height),
            new(x, dock.Bottom, width, height),
        ];
        var best = fallback;
        var distance = double.PositiveInfinity;
        foreach (var option in aroundDock)
        {
            if (option.Left < 0 || option.Top < 0 || option.Right > _width || option.Bottom > CanvasHeight)
            {
                continue;
            }

            var offset = Math.Abs(option.X - x) + Math.Abs(option.Y - y);
            if (offset < distance)
            {
                distance = offset;
                best = option;
            }
        }

        return best;
    }

    private Rect ConstrainResize(Rect candidate, Rect fallback)
    {
        if (DockObstacle() is not { } dock || !Overlaps(candidate, dock))
        {
            return candidate;
        }

        var widthAtDock = dock.Left - candidate.X;
        var heightAtDock = dock.Top - candidate.Y;
        if (widthAtDock >= 32 && (heightAtDock < TitleHeight + 16 ||
            widthAtDock * candidate.Height >= heightAtDock * candidate.Width))
        {
            return new Rect(candidate.X, candidate.Y, widthAtDock, candidate.Height);
        }

        return heightAtDock >= TitleHeight + 16
            ? new Rect(candidate.X, candidate.Y, candidate.Width, heightAtDock)
            : fallback;
    }

    private static bool Overlaps(Rect first, Rect second) =>
        first.Left < second.Right && first.Right > second.Left &&
        first.Top < second.Bottom && first.Bottom > second.Top;

    private static double ClampDimension(double value, double available, double minimum)
    {
        available = Math.Max(1, available);
        return Math.Clamp(value, Math.Min(minimum, available), available);
    }

    private void ApplyTileBounds(PreviewTile tile, Rect bounds)
    {
        tile.Bounds = bounds;
        tile.Border.Width = bounds.Width;
        tile.Border.Height = bounds.Height;
        Canvas.SetLeft(tile.Border, bounds.X);
        Canvas.SetTop(tile.Border, bounds.Y);
        UpdateThumbnail(tile);
    }

    private byte ThumbnailOpacity => !_editingDesktop ? (byte)Math.Round(_previewOpacity * byte.MaxValue) : (byte)0;

    private void UpdateThumbnail(PreviewTile tile)
    {
        var bounds = tile.Bounds;
        _ = tile.Thumbnail?.UpdateBounds(
            Pixels(bounds.X + 6), Pixels(DesktopStripHeight + bounds.Y + 6),
            Pixels(bounds.Width - 12), Pixels(bounds.Height - TitleHeight - 8), ThumbnailOpacity);
    }

    private DesktopThumbnail? CreateThumbnail(PreviewTile tile) => DesktopThumbnail.TryCreate(
        _hwnd, (nint)tile.Handle,
        Pixels(tile.Bounds.X + 6), Pixels(DesktopStripHeight + tile.Bounds.Y + 6),
        Pixels(tile.Bounds.Width - 12), Pixels(tile.Bounds.Height - TitleHeight - 8), ThumbnailOpacity);

    private int Pixels(double value) => (int)Math.Round(value * _scale);

    private void ClearThumbnails()
    {
        foreach (var tile in _tiles)
        {
            tile.Thumbnail?.Dispose();
        }
    }

    private sealed class PreviewTile(int index, long handle, Border border, Rect bounds)
    {
        public int Index { get; } = index;
        public SolidColorBrush Outline { get; } = new();
        public double Selection { get; set; }
        public long Handle { get; } = handle;
        public Border Border { get; } = border;
        public Rect Bounds { get; set; } = bounds;
        public DesktopThumbnail? Thumbnail { get; set; }
        public int ZIndex { get; set; }
    }

    private static Brush Brush(string key) => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];
}
