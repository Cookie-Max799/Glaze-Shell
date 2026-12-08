using GlazeShell.Core.Switching;
using GlazeShell.Windows.Switching;
using GlazeShell.Windows.WindowManagement;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using DrawingRect = System.Drawing.Rectangle;
using DrawingRectF = System.Drawing.RectangleF;

namespace GlazeShell.App;

internal sealed partial class AppSwitcherWindow
{
    private readonly List<TaskDesktopScene> _taskDesktopScenes = [];
    private readonly Border _taskDesktopTray = new();
    private readonly Border _taskDesktopHeader = new();
    private const double TaskDesktopCaptionHeight = 30;
    private readonly LinearGradientBrush _taskDesktopTrayFill = new()
    {
        StartPoint = new Point(0.5, 0),
        EndPoint = new Point(0.5, 1),
    };

    private void AttachTaskDesktopTray(Grid root)
    {
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 0 });
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 0.20 });
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 1 });

        _taskDesktopTray.Background = _taskDesktopTrayFill;
        _taskDesktopTray.CornerRadius = new CornerRadius(0, 0, 18, 18);
        _taskDesktopTray.Margin = new Thickness(0, TaskViewGeometry.TopBarHeight, 0, 6);
        _taskDesktopTray.HorizontalAlignment = HorizontalAlignment.Center;
        _taskDesktopTray.IsHitTestVisible = false;
        _taskDesktopTray.Visibility = Visibility.Collapsed;
        root.Children.Add(_taskDesktopTray);

        _taskDesktopHeader.Height = 20;
        _taskDesktopHeader.Padding = new Thickness(12, 0, 12, 0);
        _taskDesktopHeader.Margin = new Thickness(0, 5, 0, 0);
        _taskDesktopHeader.Background = _overviewFill;
        _taskDesktopHeader.CornerRadius = new CornerRadius(10);
        _taskDesktopHeader.VerticalAlignment = VerticalAlignment.Top;
        _taskDesktopHeader.HorizontalAlignment = HorizontalAlignment.Center;
        _taskDesktopHeader.IsHitTestVisible = false;
        _taskDesktopHeader.Visibility = Visibility.Collapsed;
        _taskDesktopHeader.Child = new TextBlock
        {
            Text = "Рабочие столы",
            Foreground = _overviewPrimary,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        root.Children.Add(_taskDesktopHeader);
    }

    private void SetTaskDesktopTrayPalette(global::Windows.UI.Color fill, global::Windows.UI.Color? attachedFill, bool highContrast)
    {
        var stops = _taskDesktopTrayFill.GradientStops;
        var tint = highContrast ? fill : attachedFill ?? fill;
        var alpha = highContrast || !_themes.TransparencyEnabled ? byte.MaxValue :
            attachedFill?.A ?? GlazeShell.App.Theming.GlazePalette.GlassAlphaFor(_themes.TopBarTransparency);
        stops[0].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, alpha);
        stops[1].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, (byte)(alpha + (255 - alpha) * 0.08));
        stops[2].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, (byte)(alpha + (255 - alpha) * 0.16));
    }

    private double TaskDesktopPreviewWidth => Math.Min(Math.Clamp(_width * 0.21, 208, 280),
        Math.Max(1, _width - 2 * (Gap + TaskViewGeometry.TrayPadding)));
    private double TaskDesktopPreviewHeight => Math.Clamp(TaskDesktopPreviewWidth * _height / Math.Max(1, _width) + 18, 110, 178);
    private double TaskDesktopStripHeight => TaskViewGeometry.PreviewTop + TaskDesktopPreviewHeight + TaskDesktopCaptionHeight + 14;

    private Canvas BuildTaskDesktopScene(IReadOnlyList<DesktopWindowInfo> windows, DesktopCardBrushes palette)
    {
        var surface = new Canvas { Margin = new Thickness(8, 8, 8, 28), IsHitTestVisible = false };
        var scene = new TaskDesktopScene(surface);
        _taskDesktopScenes.Add(scene);
        var placeholderFill = _themes.HighContrast ? palette.Fill : new SolidColorBrush(
            GlazeShell.App.Theming.GlazePalette.WithAlpha(palette.Fill.Color, 120));
        foreach (var window in windows.Take(18).Reverse())
        {
            if (window.WindowHandle == 0) continue;
            var placeholder = new Border
            {
                Background = placeholderFill,
                BorderBrush = palette.Outline,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Visibility = Visibility.Collapsed,
                Child = CreateDesktopWindowIcon(window, size: 12, foreground: palette.Primary),
            };
            var identity = PreviewWindowIdentity.Read((nint)window.WindowHandle);
            if (identity.Exists && !identity.IsCaptureExcluded &&
                _previewFrames.TryGetValue(identity, out var cached) && Environment.TickCount64 - cached.CapturedAt < 300_000)
            {
                var snapshot = new Image { Stretch = Stretch.UniformToFill };
                SetPreviewImage(snapshot, cached.Frame);
                placeholder.Child = snapshot;
            }
            Canvas.SetZIndex(placeholder, scene.Windows.Count);
            surface.Children.Add(placeholder);
            scene.Windows.Add(new TaskDesktopSource(identity, placeholder));
        }
        surface.Loaded += (_, _) => RefreshTaskViewThumbnails(resample: true);
        return surface;
    }

    private void OnTaskDesktopScrolled()
    {
        if (_persistentOverview && _presenting) RefreshTaskViewThumbnails(resample: false);
    }

    private void ClearTaskDesktopScenes()
    {
        foreach (var scene in _taskDesktopScenes)
            foreach (var source in scene.Windows)
                source.DisposeThumbnails();
        _taskDesktopScenes.Clear();
    }

    private void RefreshTaskViewThumbnails(bool resample)
    {
        if (!_persistentOverview || !_presenting || !_desktopDetailsVisible || _taskDesktopScenes.Count == 0) return;

        if (_editingDesktop || _commitHandoff || _commitAt != 0 || _desktopScroll.ActualWidth <= 0)
        {
            foreach (var scene in _taskDesktopScenes)
                foreach (var source in scene.Windows)
                    source.HideThumbnails();
            return;
        }

        var root = (UIElement)Content;
        var inset = Gap + TaskViewGeometry.TrayPadding;
        var viewport = _desktopScroll.TransformToVisual(root).TransformBounds(
            new Rect(inset, TaskViewGeometry.PreviewTop, Math.Max(0, _desktopScroll.ActualWidth - 2 * inset),
                Math.Max(0, _desktopScroll.ActualHeight - TaskViewGeometry.PreviewTop)));
        var monitor = new DrawingRect(_screen.X, _screen.Y, _screen.Width, _screen.Height);
        // Desktop cards do not fade with the paginated window list. They do fade when the whole overview opens.
        var opacity = (byte)Math.Round(((UIElement)Content).Opacity * _overviewChrome.Opacity * byte.MaxValue);
        foreach (var scene in _taskDesktopScenes)
        {
            var surface = scene.Surface;
            if (surface.ActualWidth <= 0 || surface.ActualHeight <= 0) continue;
            var desktop = TaskViewGeometry.Fit(monitor, new DrawingRectF(0, 0,
                (float)surface.ActualWidth, (float)surface.ActualHeight));
            var origin = surface.TransformToVisual(root).TransformPoint(new Point(0, 0));
            if (origin.X >= viewport.Right || origin.X + surface.ActualWidth <= viewport.Left)
            {
                foreach (var source in scene.Windows) source.DisposeThumbnails();
                continue;
            }

            foreach (var source in scene.Windows)
            {
                if (resample || !source.Measured)
                {
                    source.Measured = true;
                    source.HasBounds = false;
                    if ((!source.Identity.Exists || source.Identity.IsCaptureExcluded) && source.Placeholder.Child is Image)
                        source.Placeholder.Child = null;
                    if (source.Identity.Exists &&
                        (OverlayWindow.TryGetWindowBounds(source.Identity.Handle, out var bounds) ||
                         OverlayWindow.TryGetRestoreBounds(source.Identity.Handle, out bounds)))
                    {
                        source.HasBounds = true;
                        source.Window = bounds;
                    }
                    source.CanShowLive = source.HasBounds && !source.Identity.IsCaptureExcluded &&
                        (DesktopThumbnail.CanUseLiveSource(source.Identity.Handle) || DesktopThumbnail.IsMinimizedSource(source.Identity.Handle));
                }

                source.Visible = default;
                if (source.HasBounds)
                {
                    var window = source.Window;
                    var projected = TaskViewGeometry.Project(monitor, new DrawingRect(window.X, window.Y, window.Width, window.Height), desktop);
                    if (!projected.IntersectsWith(desktop))
                    {
                        var offset = (scene.Windows.IndexOf(source) % 5) * 0.05f;
                        projected = new DrawingRectF(desktop.X + desktop.Width * (0.08f + offset),
                            desktop.Y + desktop.Height * (0.08f + offset), desktop.Width * 0.68f, desktop.Height * 0.68f);
                    }
                    var visible = DrawingRectF.Intersect(projected, desktop);
                    if (visible.Width >= 2 && visible.Height >= 2)
                    {
                        source.Full = PixelFromTaskRect(origin.X + projected.X, origin.Y + projected.Y,
                            projected.Width, projected.Height);
                        var left = Math.Max(origin.X + visible.Left, viewport.Left);
                        var top = Math.Max(origin.Y + visible.Top, viewport.Top);
                        var right = Math.Min(origin.X + visible.Right, viewport.Right);
                        var bottom = Math.Min(origin.Y + visible.Bottom, viewport.Bottom);
                        if (right > left && bottom > top)
                            source.Visible = PixelFromTaskRect(left, top, right - left, bottom - top);

                        Canvas.SetLeft(source.Placeholder, visible.Left);
                        Canvas.SetTop(source.Placeholder, visible.Top);
                        source.Placeholder.Width = visible.Width;
                        source.Placeholder.Height = visible.Height;
                        // Icons are useful on larger silhouettes; on very small windows the outline is enough.
                        if (source.Placeholder.Child is FrameworkElement icon)
                            icon.Visibility = visible.Width >= 15 && visible.Height >= 15 ? Visibility.Visible : Visibility.Collapsed;
                        source.Placeholder.Visibility = Visibility.Visible;
                        continue;
                    }
                }
                source.Placeholder.Visibility = Visibility.Collapsed;
            }

            for (var index = 0; index < scene.Windows.Count; index++)
            {
                var source = scene.Windows[index];
                if (!source.CanShowLive)
                {
                    source.DisposeThumbnails();
                    continue;
                }

                if (source.Visible.Width <= 0 || source.Visible.Height <= 0)
                {
                    source.HideThumbnails();
                    continue;
                }

                scene.Fragments.Clear();
                scene.Fragments.Add(source.Visible);
                for (var higher = index + 1; higher < scene.Windows.Count && scene.Fragments.Count > 0; higher++)
                {
                    var cover = scene.Windows[higher].Visible;
                    if (cover.Width > 0 && cover.Height > 0) SubtractThumbnailCover(scene.Fragments, cover);
                }
                ApplyTaskDesktopFragments(source, scene.Fragments, opacity);
            }
        }
    }

    private PixelRect PixelFromTaskRect(double x, double y, double width, double height)
    {
        var left = Pixels(x);
        var top = Pixels(y);
        return new PixelRect(left, top, Pixels(x + width) - left, Pixels(y + height) - top);
    }

    private void ApplyTaskDesktopFragments(TaskDesktopSource source, List<PixelRect> fragments, byte opacity)
    {
        if (fragments.Count == 0 || opacity == 0)
        {
            source.HideThumbnails();
            return;
        }

        // A cap avoids spawning many native thumbnails when many overlapping windows cut a tiny preview into pieces.
        var fragmentCount = Math.Min(fragments.Count, 5);
        var rendered = false;
        for (var i = 0; i < fragmentCount; i++)
        {
            if (i == source.Thumbnails.Count)
            {
                var full = source.Full;
                if (!source.Identity.Exists || source.Identity.IsCaptureExcluded ||
                    !(DesktopThumbnail.CanUseLiveSource(source.Identity.Handle) || DesktopThumbnail.IsMinimizedSource(source.Identity.Handle))) break;
                if (DesktopThumbnail.TryCreate(_hwnd, source.Identity.Handle, full.X, full.Y,
                    full.Width, full.Height, opacity: 0, fit: false) is not { } native) break;
                source.Thumbnails.Add(native);
            }
            if (source.Thumbnails[i].UpdateClippedBounds(source.Full, fragments[i], opacity))
                rendered = true;
            else
            {
                source.DisposeThumbnails();
                rendered = false;
                break;
            }
        }
        for (var i = fragmentCount; i < source.Thumbnails.Count; i++)
            _ = source.Thumbnails[i].UpdateClippedBounds(source.Full, default, 0);
        if (rendered) source.Placeholder.Visibility = Visibility.Collapsed;
    }

    private sealed class TaskDesktopScene(Canvas surface)
    {
        public Canvas Surface { get; } = surface;
        public List<TaskDesktopSource> Windows { get; } = [];
        public List<PixelRect> Fragments { get; } = [];
    }

    private sealed class TaskDesktopSource(PreviewWindowIdentity identity, Border placeholder)
    {
        public PreviewWindowIdentity Identity { get; } = identity;
        public Border Placeholder { get; } = placeholder;
        public bool Measured { get; set; }
        public bool HasBounds { get; set; }
        public bool CanShowLive { get; set; }
        public PixelRect Window { get; set; }
        public PixelRect Full { get; set; }
        public PixelRect Visible { get; set; }
        public List<DesktopThumbnail> Thumbnails { get; } = [];

        public void HideThumbnails()
        {
            foreach (var thumbnail in Thumbnails) _ = thumbnail.UpdateClippedBounds(Full, default, 0);
        }

        public void DisposeThumbnails()
        {
            foreach (var thumbnail in Thumbnails) thumbnail.Dispose();
            Thumbnails.Clear();
        }
    }
}
