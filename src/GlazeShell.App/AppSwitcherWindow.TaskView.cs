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
    private readonly Microsoft.UI.Xaml.Shapes.Path _taskDesktopTrayShape = new() { IsHitTestVisible = false };
    private readonly Border _taskDesktopHeader = new();
    private const double TaskDesktopCaptionHeight = 30;
    private const double TaskDesktopSelectedScale = 1.06;
    private readonly Dictionary<Border, (CompositeTransform Transform, double From, double To, long Started)> _taskDesktopZooms = [];
    private UiFrameLoop? _taskDesktopZoomLoop;
    private readonly LinearGradientBrush _taskDesktopTrayFill = new()
    {
        StartPoint = new Point(0.5, 0),
        EndPoint = new Point(0.5, 1),
    };

    private void AttachTaskDesktopTray(Grid root)
    {
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 0 });
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 0.10 });
        _taskDesktopTrayFill.GradientStops.Add(new GradientStop { Offset = 1 });

        _taskDesktopTrayShape.Fill = _taskDesktopTrayFill;
        _taskDesktopTray.Child = _taskDesktopTrayShape;
        _taskDesktopTray.SizeChanged += (_, _) => UpdateTaskDesktopTrayOutline();
        _taskDesktopTray.Margin = new Thickness(0, TaskViewGeometry.TrayTop, 0, 4);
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

    private void UpdateTaskDesktopTrayOutline()
    {
        var width = _taskDesktopTray.ActualWidth;
        var height = _taskDesktopTray.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var shoulder = Math.Min(14, width / 8);
        var radius = Math.Min(18, Math.Min((width - 2 * shoulder) / 2, height / 3));
        var figure = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
        void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new Point(x, y) });
        void Curve(double cx, double cy, double x, double y) => figure.Segments.Add(
            new QuadraticBezierSegment { Point1 = new Point(cx, cy), Point2 = new Point(x, y) });

        Line(width, 0);
        Curve(width - shoulder, 0, width - shoulder, shoulder);
        Line(width - shoulder, height - radius);
        Curve(width - shoulder, height, width - shoulder - radius, height);
        Line(shoulder + radius, height);
        Curve(shoulder, height, shoulder, height - radius);
        Line(shoulder, shoulder);
        Curve(shoulder, 0, 0, 0);
        var outline = new PathGeometry();
        outline.Figures.Add(figure);
        _taskDesktopTrayShape.Data = outline;
    }

    private void SetTaskDesktopTrayPalette(global::Windows.UI.Color fill, global::Windows.UI.Color? attachedFill, bool highContrast)
    {
        var stops = _taskDesktopTrayFill.GradientStops;
        var tint = highContrast ? fill : attachedFill ?? fill;
        var alpha = highContrast || !_themes.TransparencyEnabled ? byte.MaxValue :
            attachedFill?.A ?? GlazeShell.App.Theming.GlazePalette.GlassAlphaFor(_themes.TopBarTransparency);
        stops[0].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, (byte)(alpha * 0.72));
        stops[1].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, alpha);
        stops[2].Color = GlazeShell.App.Theming.GlazePalette.WithAlpha(tint, (byte)(alpha + (255 - alpha) * 0.16));
    }

    private double TaskDesktopPreviewWidth => Math.Min(Math.Clamp(_width * 0.21, 208, 280),
        Math.Max(1, _width - 2 * (Gap + TaskViewGeometry.TrayPadding)));
    private double TaskDesktopPreviewHeight => Math.Clamp(TaskDesktopPreviewWidth * _height / Math.Max(1, _width) + 18, 110, 178);
    private double TaskDesktopStripHeight => TaskViewGeometry.PreviewTop + TaskDesktopPreviewHeight + TaskDesktopCaptionHeight + 22;

    private void AnimateTaskDesktopChoice(Border frame, bool selected)
    {
        if (frame.RenderTransform is not CompositeTransform transform)
        {
            frame.RenderTransformOrigin = new Point(0.5, 0);
            transform = new CompositeTransform();
            frame.RenderTransform = transform;
        }

        var target = selected ? TaskDesktopSelectedScale : 1;
        if (_themes.ReduceMotion)
        {
            _taskDesktopZooms.Remove(frame);
            transform.ScaleX = transform.ScaleY = target;
            RefreshTaskViewThumbnails(resample: false);
            return;
        }

        _taskDesktopZooms[frame] = (transform, transform.ScaleX, target, System.Diagnostics.Stopwatch.GetTimestamp());
        _taskDesktopZoomLoop ??= new UiFrameLoop(DispatcherQueue, RenderTaskDesktopZoom);
        _taskDesktopZoomLoop.Start();
    }

    private void RenderTaskDesktopZoom()
    {
        foreach (var (frame, zoom) in _taskDesktopZooms.ToArray())
        {
            var progress = UiFrameLoop.Progress(zoom.Started, 175);
            var eased = 1 - Math.Pow(1 - progress, 3);
            zoom.Transform.ScaleX = zoom.Transform.ScaleY = zoom.From + (zoom.To - zoom.From) * eased;
            if (progress >= 1) _taskDesktopZooms.Remove(frame);
        }
        RefreshTaskViewThumbnails(resample: false);
        if (_taskDesktopZooms.Count == 0) _taskDesktopZoomLoop?.Stop();
    }

    private static void ClipTaskDesktopCard(FrameworkElement preview, float radius = 11)
    {
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(preview);
        var clip = visual.Compositor.CreateRoundedRectangleGeometry();
        clip.CornerRadius = new System.Numerics.Vector2(radius);
        visual.Clip = visual.Compositor.CreateGeometricClip(clip);
        void ResizeClip() =>
            clip.Size = new System.Numerics.Vector2((float)preview.ActualWidth, (float)preview.ActualHeight);
        preview.SizeChanged += (_, _) => ResizeClip();
        ResizeClip();
    }

    private Canvas BuildTaskDesktopScene(IReadOnlyList<DesktopWindowInfo> windows, DesktopCardBrushes palette)
    {
        var surface = new Canvas { Margin = new Thickness(10, 10, 10, 29), IsHitTestVisible = false, UseLayoutRounding = true };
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
                BorderBrush = _themes.HighContrast ? palette.Outline : null,
                BorderThickness = new Thickness(_themes.HighContrast ? 1 : 0),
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
                ClipTaskDesktopCard(placeholder, radius: 3);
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
        _taskDesktopZoomLoop?.Stop();
        _taskDesktopZooms.Clear();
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
        var inset = Gap;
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
            var screenBounds = surface.TransformToVisual(root).TransformBounds(
                new Rect(0, 0, surface.ActualWidth, surface.ActualHeight));
            if (screenBounds.X >= viewport.Right || screenBounds.Right <= viewport.Left)
            {
                foreach (var source in scene.Windows) source.DisposeThumbnails();
                continue;
            }

            var sx = screenBounds.Width / surface.ActualWidth;
            var sy = screenBounds.Height / surface.ActualHeight;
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
                        source.Full = PixelFromTaskRect(screenBounds.X + projected.X * sx, screenBounds.Y + projected.Y * sy,
                            projected.Width * sx, projected.Height * sy);
                        var left = Math.Max(screenBounds.X + visible.Left * sx, viewport.Left);
                        var top = Math.Max(screenBounds.Y + visible.Top * sy, viewport.Top);
                        var right = Math.Min(screenBounds.X + visible.Right * sx, viewport.Right);
                        var bottom = Math.Min(screenBounds.Y + visible.Bottom * sy, viewport.Bottom);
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
                ClipThumbnailsToOverviewBar(scene.Fragments);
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
