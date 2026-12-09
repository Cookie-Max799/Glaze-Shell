using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using GlazeShell.App.Theming;
using GlazeShell.Core.Display;
using GlazeShell.Core.Models;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using global::Windows.Graphics;
using global::Windows.UI;

namespace GlazeShell.App;

internal readonly record struct DockPreviewColors(Color Fill, Color Text, Color Border, Color Accent, Color Tint, bool HighContrast);

/// <summary>Short-lived non-activating window; DWM renders only permitted source windows.</summary>
internal sealed class DockPreviewsWindow : Window
{
    private const double Margin = 11;
    private const int PageSize = 3;
    private const double SelectorFooter = 38;
    private Selector? _selector;
    private PixelRect _previousPage, _nextPage;
    private int _pageDirection;
    private long _pageHoverAt;
    private bool _pageAdvanced;
    private const double Header = 30;
    private const double CloseControl = 22;
    private readonly ThemeApplicator _themes;
    private readonly DockPreviewFrameCache? _snapshots;
    private readonly nint _handle;
    private readonly Canvas _surface = new();
    private readonly Border _frame = new();
    private readonly UiFrameLoop _motion;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refresh;
    private readonly List<Card> _cards = [];
    private PixelRect _target;
    private double _scale;
    private long _start;
    private double _from;
    private double _progress;
    private bool _closing;
    private bool _opened;
    private bool _selectionAccepted;
    private int _lastY;
    private long _lastSourceCheck;
    private const int SourceRefreshMilliseconds = 130;

    internal DockPreviewsWindow(ThemeApplicator themes, DockPreviewFrameCache? snapshots = null)
    {
        _themes = themes;
        _snapshots = snapshots;
        _frame.Child = _surface;
        Content = _frame;
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
        }
        _handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        OverlayWindow.MakeTopMostToolWindow(_handle, useRedirectionBitmap: true);
        OverlayWindow.SetNonActivating(_handle, true);
        OverlayWindow.UseRoundedCorners(_handle);
        _motion = new UiFrameLoop(DispatcherQueue, Render);
        _refresh = DispatcherQueue.CreateTimer();
        _refresh.Interval = TimeSpan.FromMilliseconds(SourceRefreshMilliseconds);
        _refresh.Tick += (_, _) => { if (_opened) ApplyFrame(); };
        Closed += (_, _) => { _motion.Stop(); _refresh.Stop(); ClearCards(); };
    }

    internal event Action? SelectionPressed;
    internal event Action<WindowInfo, PreviewWindowIdentity>? Selected;
    internal event Action<WindowInfo>? CloseRequested;

    internal bool Contains(int x, int y) => _opened && !_closing &&
        x >= _target.X && x < _target.X + _target.Width &&
        y >= _lastY && y < _lastY + _target.Height;

    internal bool ShowPreviews(string name, IReadOnlyList<WindowInfo> windows, MonitorInfo monitor, int anchor, int dockTop,
        DockPreviewColors colors, bool dragSelector = false)
    {
        _selector = dragSelector ? new Selector(name, windows, monitor, anchor, dockTop, colors) : null;
        _pageDirection = 0;
        _pageAdvanced = false;
        return OpenPage(name, windows, monitor, anchor, dockTop, colors, 0);
    }

    private bool OpenPage(string name, IReadOnlyList<WindowInfo> windows, MonitorInfo monitor, int anchor, int dockTop,
        DockPreviewColors colors, int page)
    {
        if (windows.Count == 0) return false;
        ClosePreviews(immediate: true);
        _previousPage = _nextPage = default;
        _scale = monitor.ScaleFactor;
        var startIndex = page * PageSize;
        var count = Math.Min(PageSize, windows.Count - startIndex);
        var bounds = monitor.Bounds;
        var paging = _selector is not null && windows.Count > PageSize;
        var footer = paging ? SelectorFooter : 0;
        var captions = windows.Skip(startIndex).Take(count).Select(window => DockPreviewCaption.ForWindow(window.Title, name)).ToArray();
        var captionSpace = captions.Any(caption => caption is not null) ? 24 : 0;
        var showClose = _selector is null;
        const double headerY = 7;
        const double headerGap = 8;
        const double cardY = Header + 4;
        var allowedWidth = bounds.Width / _scale - 2 * Margin - 10;
        var allowedHeight = (dockTop - bounds.Y) / _scale - cardY - footer - Margin - captionSpace - 10;
        if (allowedWidth < 60 || allowedHeight < 38) return false;
        var identities = new PreviewWindowIdentity[count];
        var aspects = new double[count];
        for (var index = 0; index < count; index++)
        {
            var identity = ParseIdentity(windows[startIndex + index]);
            identities[index] = identity;
            aspects[index] = ReadSourceAspect(identity);
        }

        var frames = DockPreviewLayout.Create(aspects, allowedWidth, allowedHeight);
        if (frames.Length != count) return false;
        var rowWidth = frames[^1].SlotX + frames[^1].SlotWidth;
        var rowHeight = Math.Max(42, frames.Max(frame => frame.Y + frame.Height));
        var title = showClose && windows.Count > count ? $"{name}   ·   +{windows.Count - count}" : name;
        var heading = new TextBlock { Text = title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        heading.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var firstCloseWidth = Math.Min(frames[0].SlotWidth, CloseControl);
        var headingReserve = showClose ? Math.Max(0, Math.Min(180, heading.DesiredSize.Width) + headerGap + firstCloseWidth - frames[0].SlotWidth) : 0;
        headingReserve = Math.Min(headingReserve, Math.Max(0, allowedWidth - rowWidth));
        var bodyWidth = Math.Max(Math.Min(allowedWidth, paging ? 220 : 94), rowWidth + headingReserve);
        var rowX = Margin + headingReserve + (bodyWidth - headingReserve - rowWidth) / 2;
        var width = Pixels(2 * Margin + bodyWidth);
        var height = Pixels(cardY + rowHeight + captionSpace + Margin + footer);
        var left = Math.Clamp(anchor - width / 2, bounds.X + Pixels(4), bounds.X + bounds.Width - width - Pixels(4));
        var top = Math.Max(bounds.Y, dockTop - height - Pixels(9));
        if (top + height >= dockTop) return false;
        _target = new PixelRect(left, top, width, height);

        var inner = colors.HighContrast ? colors.Fill : Mix(colors.Fill, colors.Tint, .36);
        _frame.Background = new LinearGradientBrush
        {
            StartPoint = new global::Windows.Foundation.Point(0, 0),
            EndPoint = new global::Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop { Color = colors.HighContrast ? colors.Fill : Mix(colors.Fill, colors.Tint, .16), Offset = 0 },
                new GradientStop { Color = colors.Fill, Offset = 1 }
            }
        };
        var primary = new SolidColorBrush(colors.Text);
        var secondary = new SolidColorBrush(colors.Text);
        var border = new SolidColorBrush(colors.HighContrast ? colors.Border : Mix(colors.Fill, colors.Border, .48));
        var accent = new SolidColorBrush(colors.Accent);
        var cardFill = new SolidColorBrush(inner);
        var matte = (uint)(inner.R << 16 | inner.G << 8 | inner.B);
        var titleWidth = showClose ? rowX + frames[0].SlotWidth - firstCloseWidth - Margin - headerGap : bodyWidth;
        heading.Foreground = primary;
        var titleRow = new Border { Width = Math.Max(1, titleWidth), Height = CloseControl,
            Child = heading, IsHitTestVisible = false };
        Canvas.SetLeft(titleRow, Margin);
        Canvas.SetTop(titleRow, headerY);
        _surface.Children.Add(titleRow);
        for (var index = 0; index < count; index++)
        {
            var window = windows[startIndex + index];
            var frame = frames[index];
            var x = rowX + frame.X;
            var slotX = rowX + frame.SlotX;
            var y = cardY + frame.Y;
            var cardWidth = frame.Width;
            var cardHeight = frame.Height;
            var titleY = y + cardHeight + 5;
            var placeholder = new FontIcon { Glyph = "\uE737", FontSize = 23, Foreground = secondary };
            var snapshot = new Image { Stretch = Stretch.Fill, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
            var visual = ElementCompositionPreview.GetElementVisual(snapshot);
            var snapshotClip = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(snapshotClip);
            var content = new Grid { IsHitTestVisible = false };
            content.Children.Add(placeholder);
            content.Children.Add(snapshot);

            var card = new Border
            {
                Width = cardWidth, Height = cardHeight,
                BorderBrush = border, BorderThickness = new Thickness(1), Background = cardFill,
                CornerRadius = new CornerRadius(8),
                Child = content,
            };
            Canvas.SetLeft(card, x);
            Canvas.SetTop(card, y);
            _surface.Children.Add(card);
            if (captions[index] is { } caption) AddText(caption, slotX + 2, titleY, Math.Max(1, frame.SlotWidth - 4), primary, 11);
            var interaction = new Border
            {
                Width = frame.SlotWidth, Height = Math.Max(42, cardHeight + captionSpace),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(interaction, window.Title);
            Canvas.SetLeft(interaction, slotX);
            Canvas.SetTop(interaction, y);
            _surface.Children.Add(interaction);
            interaction.PointerEntered += (_, _) => interaction.BorderBrush = accent;
            interaction.PointerExited += (_, _) => interaction.BorderBrush = null;
            if (showClose) interaction.PointerPressed += (_, _) => SelectionPressed?.Invoke();
            var cardIdentity = identities[index];
            interaction.Tapped += (_, args) =>
            {
                args.Handled = true;
                if (!_opened || _closing || _selectionAccepted || !cardIdentity.Exists) return;
                _selectionAccepted = true;
                Selected?.Invoke(window, cardIdentity);
            };

            if (showClose)
                AddCloseButton(window, identities[index], slotX + frame.SlotWidth - Math.Min(frame.SlotWidth, CloseControl),
                    headerY, Math.Min(frame.SlotWidth, CloseControl), primary, cardFill);

            var inset = Math.Min(2, Math.Min(cardWidth, cardHeight) / 4);
            var media = new PixelRect(Pixels(x + inset), Pixels(y + inset),
                Math.Max(1, Pixels(cardWidth - 2 * inset)), Math.Max(1, Pixels(cardHeight - 2 * inset)));
            var hit = new PixelRect(Pixels(slotX), Pixels(y), Math.Max(1, Pixels(frame.SlotWidth)),
                Math.Max(1, Pixels(interaction.Height)));
            _cards.Add(new Card(window, identities[index], media, hit, content, placeholder, snapshot, snapshotClip,
                interaction, matte, accent));
        }

        if (paging)
        {
            var y = cardY + rowHeight + captionSpace + 4;
            var split = bodyWidth / 3;
            var pages = (windows.Count + PageSize - 1) / PageSize;
            if (page > 0) _previousPage = AddPager("‹", Margin, y, split, primary, cardFill);
            AddText($"{page + 1} / {pages}", Margin + split + 5, y + 7, split, primary, 11);
            if (page + 1 < pages) _nextPage = AddPager("›", Margin + 2 * split, y, split, primary, cardFill);
        }
        _opened = true;
        _selectionAccepted = false;
        _lastSourceCheck = 0;
        _progress = _from = _themes.ReduceMotion ? 1 : 0;
        _lastY = int.MinValue;
        _start = Stopwatch.GetTimestamp();
        ApplyFrame();
        // A window region opts out of smooth DWM rounding on Windows 11.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            _ = OverlayWindow.ApplyRoundedRegion(_handle, new PixelRegion(new PixelRect(0, 0, width, height), Pixels(15)), true);
        OverlayWindow.ShowWithoutActivation(_handle);
        OverlayWindow.RaiseTopMost(_handle);
        _refresh.Start();
        if (!_themes.ReduceMotion) _motion.Start();
        return true;
    }

    private void AddCloseButton(WindowInfo window, PreviewWindowIdentity identity, double x, double y,
        double width, Brush foreground, Brush fill)
    {
        var close = new Button
        {
            Width = width, Height = CloseControl,
            MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
            Background = fill, Foreground = foreground,
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, $"Закрыть окно: {window.Title}");
        close.Click += (_, _) =>
        {
            if (_opened && !_closing && _selector is null && identity.Exists)
                CloseRequested?.Invoke(window);
        };
        Canvas.SetLeft(close, x);
        Canvas.SetTop(close, y);
        _surface.Children.Add(close);
    }

    internal WindowInfo? WindowAt(int screenX, int screenY)
    {
        if (!Contains(screenX, screenY)) return null;
        foreach (var card in _cards)
            if (Hits(card.Hit, screenX - _target.X, screenY - _lastY)) return card.Window;
        return null;
    }

    internal void HighlightDragTarget(string? windowId)
    {
        foreach (var card in _cards)
            card.Interaction.BorderBrush = windowId == card.Window.Id ? card.Accent : null;
    }

    internal void UpdateDragSelector(int screenX, int screenY, long now)
    {
        if (_selector is not { } selector || !_opened || _closing) return;
        var x = screenX - _target.X;
        var y = screenY - _lastY;
        var direction = Hits(_previousPage, x, y) ? -1 : Hits(_nextPage, x, y) ? 1 : 0;
        if (direction == 0)
        {
            _pageDirection = 0;
            _pageAdvanced = false;
            return;
        }
        if (_pageAdvanced) return;
        if (direction != _pageDirection)
        {
            _pageDirection = direction;
            _pageHoverAt = now;
            return;
        }
        if (now - _pageHoverAt < 500) return;

        _pageAdvanced = true;
        selector.Page += direction;
        _ = OpenPage(selector.Name, selector.Windows, selector.Monitor, selector.Anchor, selector.DockTop, selector.Colors, selector.Page);
    }

    private PixelRect AddPager(string glyph, double x, double y, double width, Brush foreground, Brush fill)
    {
        var pill = new Border
        {
            Width = width, Height = 26, CornerRadius = new CornerRadius(8), Background = fill,
            Child = new TextBlock { Text = glyph, Foreground = foreground, FontSize = 17,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        Canvas.SetLeft(pill, x);
        Canvas.SetTop(pill, y);
        _surface.Children.Add(pill);
        return new PixelRect(Pixels(x), Pixels(y), Pixels(width), Pixels(26));
    }

    private static bool Hits(PixelRect bounds, int x, int y) =>
        x >= bounds.X && y >= bounds.Y && x < bounds.X + bounds.Width && y < bounds.Y + bounds.Height;

    private double ReadSourceAspect(PreviewWindowIdentity identity)
    {
        if (!identity.Exists) return double.NaN;
        if (DesktopThumbnail.IsMinimizedSource(identity.Handle) &&
            _snapshots?.Read(identity) is { } saved)
            return saved.Width / (double)saved.Height;
        if (!identity.IsCaptureExcluded &&
            DesktopThumbnail.CanUseLiveSource(identity.Handle))
        {
            using var thumbnail = DesktopThumbnail.TryCreate(_handle, identity.Handle, 0, 0, 4, 4, opacity: 0);
            if (thumbnail is not null)
            {
                var fit = thumbnail.GetFittedBounds(new PixelRect(0, 0, 8192, 8192));
                if (fit.Width > 0 && fit.Height > 0) return (double)fit.Width / fit.Height;
            }
        }

        if (OverlayWindow.TryGetWindowBounds(identity.Handle, out var current) && current.Width > 0 && current.Height > 0)
            return (double)current.Width / current.Height;
        if (OverlayWindow.TryGetRestoreBounds(identity.Handle, out var restored) && restored.Width > 0 && restored.Height > 0)
            return (double)restored.Width / restored.Height;
        return double.NaN;
    }

    private static PreviewWindowIdentity ParseIdentity(WindowInfo window)
    {
        if (!long.TryParse(window.Id, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out var raw)) return default;
        var identity = PreviewWindowIdentity.Read((nint)raw);
        return identity.ProcessId == window.ProcessId ? identity : default;
    }

    private void AddText(string text, double x, double y, double width, Brush foreground, double fontSize)
    {
        var label = new TextBlock
        {
            Width = width, Text = text, Foreground = foreground, FontSize = fontSize,
            TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false,
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        _surface.Children.Add(label);
    }

    internal void ClosePreviews(bool immediate = false)
    {
        if (!_opened) return;
        if (immediate || _themes.ReduceMotion)
        {
            _opened = _closing = false;
            _motion.Stop();
            _refresh.Stop();
            OverlayWindow.HideWithoutActivation(_handle);
            ClearCards();
            _surface.Children.Clear();
            return;
        }
        if (_closing) return;
        _closing = true;
        _from = _progress;
        _start = Stopwatch.GetTimestamp();
        _motion.Start();
    }

    private void Render()
    {
        var time = UiFrameLoop.Progress(_start, _closing ? 130 : 185);
        _progress = _themes.ReduceMotion
            ? (_closing ? 0 : 1)
            : _from + ((_closing ? 0 : 1) - _from) * UiFrameLoop.Ease(time);
        if (_closing && time >= 1)
        {
            ClosePreviews(immediate: true);
            return;
        }
        ApplyFrame();
        if (time >= 1) _motion.Stop();
    }

    private void ApplyFrame()
    {
        var y = _target.Y + Pixels((1 - _progress) * 7);
        if (y != _lastY)
        {
            _lastY = y;
            AppWindow.MoveAndResize(new RectInt32(_target.X, y, _target.Width, _target.Height));
        }

        var opacity = (byte)Math.Round(_progress * byte.MaxValue);
        // Keep the redirected HWND backed by the themed fill, including the first visible frame.
        var now = Stopwatch.GetTimestamp();
        var refresh = _lastSourceCheck == 0 || Stopwatch.GetElapsedTime(_lastSourceCheck, now).TotalMilliseconds >= SourceRefreshMilliseconds;
        if (refresh) _lastSourceCheck = now;
        foreach (var card in _cards)
        {
            if (refresh)
            {
                var identity = card.Identity;
                var live = identity.Exists && !identity.IsCaptureExcluded && DesktopThumbnail.CanUseLiveSource(identity.Handle);
                var minimized = !live && identity.Exists && !identity.IsCaptureExcluded &&
                    DesktopThumbnail.IsMinimizedSource(identity.Handle);
                var snapshot = live || minimized ? _snapshots?.Read(identity) : null;
                var useThumbnail = DockPreviewMedia.UseLiveThumbnail(live || minimized, minimized);
                if (!useThumbnail || card.Thumbnail?.RefreshSourceSize() == false) card.ClearThumbnail();
                if (useThumbnail && card.Thumbnail is null)
                    card.Thumbnail = DesktopThumbnail.TryCreate(_handle, identity.Handle,
                        card.Region.X, card.Region.Y, card.Region.Width, card.Region.Height, opacity);
                card.SetSnapshot(snapshot, _scale);
                // The snapshot or glyph remains beneath DWM while the live layer fades in.

                if (card.WasMinimized != minimized)
                {
                    card.WasMinimized = minimized;
                    card.NextWarmAt = 0;
                }
                if (!_closing && (live || minimized) && now >= card.NextWarmAt && _snapshots?.TryWarm(identity) == true)
                    card.NextWarmAt = now + 5 * Stopwatch.Frequency;
            }

            if (card.Thumbnail?.UpdateBounds(card.Region.X, card.Region.Y, card.Region.Width, card.Region.Height, opacity) == false)
            {
                card.ClearThumbnail();
                card.SetSnapshot(_snapshots?.Read(card.Identity), _scale);
                card.Content.Opacity = 1;
            }
            card.Content.Opacity = card.Thumbnail is not null && opacity == byte.MaxValue ? 0 : 1;
            UpdateCorners(card, opacity);
        }
    }

    private void UpdateCorners(Card card, byte opacity)
    {
        if (card.Thumbnail is not { } thumbnail || opacity == 0)
        {
            card.Corners?.Hide();
            return;
        }

        var fitted = thumbnail.GetFittedBounds(card.Region);
        var repaint = fitted != card.CornerRect;
        if (repaint)
        {
            var needed = checked(fitted.Width * fitted.Height * 4);
            if (card.Pixels.Length < needed) card.Pixels = new byte[needed];
            RoundedThumbnailMask.Paint(fitted, [fitted], Pixels(6), card.Matte, card.Pixels);
            card.CornerRect = fitted;
        }

        if (!repaint && card.CornerY == _lastY && card.CornerOpacity == opacity) return;
        card.Corners ??= new LayeredDockArtwork(_handle, clickThrough: true);
        var screen = fitted with { X = fitted.X + _target.X, Y = fitted.Y + _lastY };
        if (card.Corners.Present(screen, card.Pixels, opacity, refreshPixels: repaint))
        {
            card.CornerY = _lastY;
            card.CornerOpacity = opacity;
        }
    }

    private static Color Mix(Color first, Color second, double amount) =>
        Color.FromArgb(255, Blend(first.R, second.R, amount), Blend(first.G, second.G, amount), Blend(first.B, second.B, amount));

    private static byte Blend(byte first, byte second, double amount) =>
        (byte)Math.Round(first + (second - first) * amount);

    private void ClearCards()
    {
        foreach (var card in _cards) card.ClearThumbnail();
        _cards.Clear();
    }

    private int Pixels(double dips) => (int)Math.Round(dips * _scale);

    private sealed record Selector(string Name, IReadOnlyList<WindowInfo> Windows, MonitorInfo Monitor,
        int Anchor, int DockTop, DockPreviewColors Colors)
    {
        public int Page { get; set; }
    }

    private sealed class Card(WindowInfo window, PreviewWindowIdentity identity, PixelRect region, PixelRect hit,
        Grid content, FontIcon placeholder, Image snapshot, Microsoft.UI.Composition.CompositionRoundedRectangleGeometry snapshotClip,
        Border interaction, uint matte, Brush accent)
    {
        public WindowInfo Window { get; } = window;
        public PixelRect Hit { get; } = hit;
        public Border Interaction { get; } = interaction;
        public Brush Accent { get; } = accent;
        public PreviewWindowIdentity Identity { get; } = identity;
        public PixelRect Region { get; } = region;
        public Grid Content { get; } = content;
        public long NextWarmAt { get; set; }
        public bool WasMinimized { get; set; }
        private WindowPreviewFrame? _frame;

        public void SetSnapshot(WindowPreviewFrame? frame, double scale)
        {
            if (ReferenceEquals(_frame, frame)) return;
            _frame = frame;
            if (frame is null)
            {
                snapshot.Source = null;
                snapshot.Visibility = Visibility.Collapsed;
                placeholder.Visibility = Visibility.Visible;
                return;
            }

            var sizing = Math.Min(Region.Width / (double)frame.Width, Region.Height / (double)frame.Height) / scale;
            var bitmap = new WriteableBitmap(frame.Width, frame.Height);
            using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(frame.Bgra);
            bitmap.Invalidate();
            snapshot.Width = frame.Width * sizing;
            snapshot.Height = frame.Height * sizing;
            snapshotClip.Size = new Vector2((float)snapshot.Width, (float)snapshot.Height);
            snapshotClip.CornerRadius = new Vector2((float)Math.Min(6, Math.Min(snapshot.Width, snapshot.Height) / 2));
            snapshot.Source = bitmap;
            snapshot.Visibility = Visibility.Visible;
            placeholder.Visibility = Visibility.Collapsed;
        }
        public uint Matte { get; } = matte;
        public LayeredDockArtwork? Corners { get; set; }
        public byte[] Pixels { get; set; } = [];
        public PixelRect? CornerRect { get; set; }
        public int CornerY { get; set; }
        public byte CornerOpacity { get; set; }
        public DesktopThumbnail? Thumbnail { get; set; }
        public void ClearThumbnail()
        {
            Thumbnail?.Dispose();
            Thumbnail = null;
            Corners?.Dispose();
            Corners = null;
            CornerRect = null;
        }
    }
}
